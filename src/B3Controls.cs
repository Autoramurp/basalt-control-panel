using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Sidebar navigation item for the B3 workbench (128x34 logical px).
    /// Supports an active left indicator bar, compact trailing status badge,
    /// keyboard Enter/Space, and drag-out cancellation.
    /// </summary>
    internal sealed class B3NavButton : Control, IButtonControl
    {
        private bool selected;
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;
        private B3Icon icon = B3Icon.None;
        private string badgeText = "";
        private Color badgeColor = Color.Empty;
        private bool compact;
        internal float LayoutInterpolation;
        private readonly Font normalFont;
        private readonly Font selectedFont;
        private readonly Font badgeFont;

        public DialogResult DialogResult { get; set; }

        /// <summary>
        /// Icon-rail mode used when the sidebar is collapsed: keep the icon
        /// centered and show LAN status as a dot while preserving hit target,
        /// selection, focus ring and assistive name.
        /// </summary>
        internal bool Compact
        {
            get { return compact; }
            set
            {
                if (compact == value) return;
                compact = value;
                Invalidate();
            }
        }

        public B3Icon Icon
        {
            get { return icon; }
            set
            {
                if (icon == value) return;
                icon = value;
                Invalidate();
            }
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                Invalidate();
            }
        }

        public string BadgeText
        {
            get { return badgeText; }
            set
            {
                string next = value ?? "";
                if (string.Equals(badgeText, next, StringComparison.Ordinal)) return;
                badgeText = next;
                Invalidate();
            }
        }

        public Color BadgeColor
        {
            get { return badgeColor; }
            set
            {
                if (badgeColor == value) return;
                badgeColor = value;
                Invalidate();
            }
        }

        public B3NavButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(128, 34);
            normalFont = B3Fonts.TextPx(13f, FontStyle.Regular);
            selectedFont = B3Fonts.TextPx(13f, FontStyle.Bold);
            badgeFont = B3Fonts.TextPx(10.5f, FontStyle.Bold);
        }

        public void NotifyDefault(bool value)
        {
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (string.IsNullOrEmpty(AccessibleName)) AccessibleName = Text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3nav-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3nav-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown)
            {
                SetPressed(ClientRectangle.Contains(e.Location));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
                SetPressed(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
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
            pointerDown = false;
            SetPressed(false);
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                pointerDown = false;
                pressed = false;
                UiMotion.Stop(this, "b3nav-hover");
                UiMotion.Stop(this, "b3nav-press");
                hoverT = 0f;
                pressT = 0f;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3nav-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v)
                {
                    pressT = UiMotion.Clamp01(v);
                    Invalidate();
                });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.SidebarBack);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            RectangleF rect = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
            float radius = 7f * scale;

            Color bg = DashboardPalette.SidebarBack;
            if (selected)
            {
                bg = DashboardPalette.NavSelectedBack;
                if (Enabled && hoverT > 0.01f)
                {
                    bg = UiMotion.Blend(bg, DashboardPalette.Mix(DashboardPalette.PrimaryFill,
                        DashboardPalette.SidebarBack, UiTheme.IsLight ? 0.28f : 0.22f), hoverT);
                }
            }
            else if (Enabled)
            {
                if (hoverT > 0.01f) bg = UiMotion.Blend(bg, DashboardPalette.NavHoverBack, hoverT);
                if (pressT > 0.01f) bg = UiMotion.Blend(bg, DashboardPalette.NavPressedBack, pressT);
            }

            if (bg != DashboardPalette.SidebarBack)
            {
                using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
                {
                    using (Brush fill = selected && !SystemInformation.HighContrast
                        ? (Brush)new LinearGradientBrush(rect, bg,
                            DashboardPalette.Mix(bg, DashboardPalette.SidebarBack, 0.72f), 0f)
                        : new SolidBrush(bg))
                        g.FillPath(fill, path);
                    if (selected && Enabled && !SystemInformation.HighContrast)
                    {
                        using (var edge = new Pen(Color.FromArgb(UiTheme.IsLight ? 56 : 44, DashboardPalette.PrimaryFill), Math.Max(1f, scale * 0.9f)))
                            g.DrawPath(edge, path);
                    }
                }
            }
            if (selected && Enabled)
            {
                float barW = Math.Max(2f, 2.5f * scale);
                float barH = Math.Max(10f, Height * 0.48f);
                RectangleF barRect = new RectangleF(1.5f * scale, (Height - barH) / 2f, barW, barH);
                using (GraphicsPath bp = CardPanel.RoundRectF(barRect, barW / 2f))
                using (var barBrush = new SolidBrush(DashboardPalette.PrimaryFill))
                {
                    g.FillPath(barBrush, bp);
                }
            }



            Color fg;
            if (!Enabled)
            {
                fg = DashboardPalette.DisabledFore;
            }
            else if (selected)
            {
                fg = DashboardPalette.Accent;
            }
            else
            {
                fg = hoverT > 0.01f
                    ? UiMotion.Blend(DashboardPalette.Text, DashboardPalette.Ink, hoverT * 0.5f)
                    : DashboardPalette.Text;
            }

            bool compactEnglishBadge = UiLanguage.English && !compact && !string.IsNullOrEmpty(badgeText);
            float iconSize = (compact ? 17f : (compactEnglishBadge ? 14.5f : 15.5f)) * scale;
            float iconX = compact ? (Width - iconSize) / 2f : (compactEnglishBadge ? 7f : 9f) * scale;
            float iconY = (Height - iconSize) / 2f;
            if (icon != B3Icon.None)
            {
                B3Icons.Draw(g, icon, new RectangleF(iconX, iconY, iconSize, iconSize), fg);
            }
            if (compact && icon == B3Icon.Lan && !string.IsNullOrEmpty(badgeText))
            {
                // Same state as the expanded badge, including during a busy refresh.
                float diameter = Math.Max(4f, 5f * scale);
                float x = Math.Min(Width - diameter - 2f * scale, iconX + iconSize + scale);
                float y = Math.Max(2f * scale, iconY - diameter * 0.5f);
                Color dot = badgeColor == DashboardPalette.Warning
                    ? (UiTheme.IsLight ? DashboardPalette.CardEdgeHover : DashboardPalette.PrimaryFill)
                    : badgeColor;
                using (var brush = new SolidBrush(dot))
                    g.FillEllipse(brush, x, y, diameter, diameter);
            }
            if (compact || icon == B3Icon.None && string.IsNullOrEmpty(Text))
            {
                B3Focus.Paint(g, Focused, ShowFocusCues, new RectangleF(0f, 0f, Width, Height), 7f * scale, scale);
                return;
            }

            int textX = (int)Math.Round(iconX + iconSize + (compactEnglishBadge ? 4.5f : 6f) * scale);
            int rightLimit = Width - (int)Math.Round((compactEnglishBadge ? 3f : 4f) * scale);

            if (!string.IsNullOrEmpty(badgeText))
            {
                Font bf = B3Fonts.CachedTextPx(9f, FontStyle.Bold, scale);
                Size bSize = TextRenderer.MeasureText(g, badgeText, bf,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                int padH = Math.Max(2, (int)Math.Round(3f * scale));
                int bw = bSize.Width + padH * 2;
                int bh = Math.Max(14, (int)Math.Round(16f * scale));
                int bx = rightLimit - bw;
                int by = (Height - bh) / 2;
                Color bc = badgeColor.IsEmpty ? DashboardPalette.Accent : badgeColor;
                if (!Enabled) bc = DashboardPalette.DisabledFore;
                Color bbg = DashboardPalette.Mix(bc, DashboardPalette.SidebarBack, 0.14f);
                RectangleF pill = new RectangleF(bx, by, bw, bh);
                using (GraphicsPath pp = CardPanel.RoundRectF(pill, bh / 2f))
                using (var pf = new SolidBrush(bbg))
                {
                    g.FillPath(pf, pp);
                }
                TextRenderer.DrawText(g, badgeText, bf,
                    new Rectangle(bx, by, bw, bh), bc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                rightLimit = bx - Math.Max(2, (int)Math.Round(2f * scale));
            }

            float textPx = UiLanguage.English
                ? (string.IsNullOrEmpty(badgeText) ? (12f + 1f * LayoutInterpolation) : (11.2f + 0.4f * LayoutInterpolation))
                : (13f + 1f * LayoutInterpolation);
            int availTextW = Math.Max(1, rightLimit - textX);
            Font tf = B3Fonts.CachedTextPx(textPx, selected ? FontStyle.Bold : FontStyle.Regular, scale);
            if (UiLanguage.English && !string.IsNullOrEmpty(Text))
            {
                Size measured = TextRenderer.MeasureText(g, Text, tf,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                if (measured.Width > availTextW && textPx > 8.6f)
                {
                    float shrunk = Math.Max(8.6f, textPx * ((float)availTextW / Math.Max(1, measured.Width)) * 0.94f);
                    tf = B3Fonts.CachedTextPx(shrunk, selected ? FontStyle.Bold : FontStyle.Regular, scale);
                }
            }
            Rectangle textRect = new Rectangle(textX, 0, availTextW, Height);
            TextRenderer.DrawText(g, Text, tf, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            B3Focus.Paint(g, Focused, ShowFocusCues, new RectangleF(0f, 0f, Width, Height), 7f * scale, scale);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                normalFont.Dispose();
                selectedFont.Dispose();
                badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Compact two-column version/update button in the B3 sidebar footer.
    /// Keeps existing update handlers writing full Text/ForeColor/BorderColor.
    /// </summary>
    internal sealed class B3VersionButton : Control, IButtonControl
    {
        private string leftLabel = "";
        private string rightText = "";
        private bool customFore;
        private Color borderColor = Color.Transparent;
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;
        private bool compact;
        private int valueColumnX;

        public DialogResult DialogResult { get; set; }

        /// <summary>
        /// Shared device-pixel x for the right-hand value column. The stacked
        /// "控制台" and "引擎" cards measure different label widths; pinning a
        /// common column keeps the two versions on one vertical tab stop.
        /// </summary>
        internal int ValueColumnX
        {
            get { return valueColumnX; }
            set
            {
                if (valueColumnX == value) return;
                valueColumnX = value;
                Invalidate();
            }
        }

        internal static int MeasureValueColumnX(B3VersionButton first, B3VersionButton second, float scale)
        {
            int padX = (int)Math.Round(8f * scale);
            int verX = (int)Math.Round(48f * scale);
            Font font = B3Fonts.ScaledTextPx(11.5f, FontStyle.Regular, scale);
            try
            {
                B3VersionButton[] cards = { first, second };
                for (int i = 0; i < cards.Length; i++)
                {
                    if (cards[i] == null) continue;
                    string left = cards[i].leftLabel ?? "";
                    if (left.Length == 0) continue;
                    Size leftSize = UiText.Measure(left, font,
                        new Size(10000, Math.Max(1, cards[i].Height)), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    verX = Math.Max(verX, padX + Math.Max(1, leftSize.Width) + (int)Math.Round(8f * scale));
                }
            }
            finally
            {
                font.Dispose();
            }
            return verX;
        }

        /// <summary>Icon-rail mode: center the compact version/status only.</summary>
        internal bool Compact
        {
            get { return compact; }
            set
            {
                if (compact == value) return;
                compact = value;
                Invalidate();
            }
        }

        public Color BorderColor
        {
            get { return borderColor; }
            set
            {
                if (borderColor == value) return;
                borderColor = value;
                Invalidate();
            }
        }

        public string LeftLabel
        {
            get { return leftLabel; }
            set
            {
                string next = value ?? "";
                if (leftLabel == next) return;
                leftLabel = next;
                Invalidate();
            }
        }

        public string RightText
        {
            get { return rightText; }
            set
            {
                string next = value ?? "";
                if (rightText == next) return;
                rightText = next;
                Invalidate();
            }
        }

        public void ResetPalette()
        {
            customFore = false;
            borderColor = Color.Transparent;
            Invalidate();
        }

        public void SetAccentFore(Color color)
        {
            customFore = true;
            ForeColor = color;
            Invalidate();
        }

        public B3VersionButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(128, 21);
        }

        public void NotifyDefault(bool value)
        {
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnForeColorChanged(EventArgs e)
        {
            base.OnForeColorChanged(e);
            // Detect legacy code coloring update states (amber/coral) vs neutral default.
            // Chroma alone decides: both the inherited window Ink and the legacy
            // slate (146,158,172) are low-chroma and must land on the same neutral
            // version tone; only accent colors (warning/red/green) use customFore.
            Color c = ForeColor;
            bool isNeutral = (Math.Abs(c.R - c.G) < 22 && Math.Abs(c.G - c.B) < 28);
            customFore = !isNeutral && !c.IsEmpty;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3ver-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3ver-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
                SetPressed(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                pointerDown = false;
                pressed = false;
                hoverT = 0f;
                pressT = 0f;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3ver-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v)
                {
                    pressT = UiMotion.Clamp01(v);
                    Invalidate();
                });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.SidebarBack);
        }

        private static string CompressRight(string raw, string left)
        {
            string t = (raw ?? "").Trim();
            if (t.Length == 0) return "";
            if (!string.IsNullOrEmpty(left) && t.StartsWith(left, StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(left.Length).Trim();
            }
            t = t.Replace("控制台", "").Replace("Console", "").Replace("Basalt", "").Trim();
            if (t.Length == 0) return UiLanguage.T("未检测", "Unset");
            if (t.Contains("正在检查") || t.IndexOf("Checking", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("检查中…", "Checking");
            if (t.Contains("失败") || t.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("重试", "Retry");
            if (t.Contains("需要手动") || t.IndexOf("Manual", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("手动更新", "Manual");
            if (t.Contains("更新已停止") || t.IndexOf("stopped", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("已停止", "Stopped");
            if (t.Contains("验证官方") || t.IndexOf("Verifying", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("验证中…", "Verify");
            if (t.Contains("读取官方") || t.IndexOf("Reading", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("读清单…", "Manifest");
            if (t.Contains("准备更新"))
                return UiLanguage.T("准备中…", "Prep");
            if (t.Contains("安装中"))
                return UiLanguage.T("安装中…", "Install");
            if (t.Contains("重启中") || t.IndexOf("Restarting", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("重启中…", "Restart");
            if (t.Contains("→"))
            {
                int arrow = t.IndexOf('→');
                if (arrow >= 0) return t.Substring(arrow).Trim();
            }
            if (t.Contains("最新") || t.IndexOf("latest", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int dot = t.IndexOf('·');
                if (dot > 0) t = t.Substring(0, dot).Trim();
            }
            if (t.Contains("下载") || t.IndexOf("Download", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int pct = t.IndexOf('%');
                if (pct > 0)
                {
                    int start = pct - 1;
                    while (start >= 0 && char.IsDigit(t[start])) start--;
                    return t.Substring(start + 1, pct - start);
                }
                return UiLanguage.T("下载中…", "DL…");
            }
            // Keep the version readable in the footer; full release details
            // remain on the maintenance page.
            int suffix = t.IndexOf(" · ", StringComparison.Ordinal);
            if (suffix > 0 && (t.StartsWith("v", StringComparison.OrdinalIgnoreCase) || char.IsDigit(t[0])))
                return t.Substring(0, suffix).Trim();
            if (t.Contains("本地较新") || t.IndexOf("newer", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("较新", "Newer");
            return t;
        }

        private static string CompactRight(string raw)
        {
            string t = (raw ?? "").Trim();
            if (t.Length == 0) return "";
            // In the narrow rail show only the destination version/status token.
            int arrow = t.IndexOf('→');
            if (arrow >= 0)
            {
                string after = t.Substring(arrow + 1).Trim();
                if (after.Length > 0) t = "→" + after;
            }
            t = t.Replace("→ ", "→").Replace(" · 最新", "").Replace(" · latest", "");
            if (t.StartsWith("Basalt ", StringComparison.OrdinalIgnoreCase))
                t = t.Substring(7).Trim();
            return t;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            RectangleF rect = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
            // The two version entries are intentionally low-key rows. Keep a
            // barely-there surface so they blend into the sidebar instead of
            // reading as prominent boxes, and do not draw a trailing arrow.
            Color bg = Enabled
                ? DashboardPalette.Mix(DashboardPalette.CardBack, DashboardPalette.SidebarBack, 0.06f)
                : DashboardPalette.SidebarBack;
            if (Enabled && hoverT > 0.01f)
            {
                bg = UiMotion.Blend(bg, DashboardPalette.NavHoverBack, hoverT);
                if (pressT > 0.01f) bg = UiMotion.Blend(bg, DashboardPalette.NavPressedBack, pressT);
            }
            Color subtleEdge = DashboardPalette.Mix(DashboardPalette.Line, DashboardPalette.SidebarBack, 0.28f);
            using (GraphicsPath path = CardPanel.RoundRectF(rect, 5f * scale))
            {
                using (var fill = new SolidBrush(bg)) g.FillPath(fill, path);
                Color edge = !borderColor.IsEmpty && borderColor.A > 0
                    ? borderColor
                    : subtleEdge;
                using (var pen = new Pen(edge, Math.Max(1f, scale)))
                    g.DrawPath(pen, path);
            }



            Color fg;
            if (!Enabled) fg = DashboardPalette.DisabledFore;
            else if (customFore)
            {
                // Map legacy amber/red accent tints cleanly onto B3 tokens.
                Color c = ForeColor;
                if (c.R > c.G + 40 && c.R > c.B + 40) fg = DashboardPalette.Red;
                else if (c.R > c.B + 30) fg = DashboardPalette.Warning;
                else fg = c;
            }
            else
            {
                // Both stacked version cards share one neutral tone (Text) so the
                // console and engine versions read with identical brightness.
                fg = hoverT > 0.01f
                    ? UiMotion.Blend(DashboardPalette.Text, DashboardPalette.Ink, hoverT * 0.65f)
                    : DashboardPalette.Text;
            }

            string left = string.IsNullOrEmpty(leftLabel) ? "" : leftLabel;
            string right = !string.IsNullOrEmpty(rightText) ? rightText : CompressRight(Text, left);
            if (compact)
            {
                string shortRight = CompactRight(right);
                if (shortRight.Length == 0) shortRight = "—";
                Font compactFont = B3Fonts.ScaledTextPx(9.5f, FontStyle.Regular, scale);
                try
                {
                    TextRenderer.DrawText(g, shortRight, compactFont,
                        new Rectangle(1, 0, Math.Max(1, Width - 2), Height), fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                finally
                {
                    compactFont.Dispose();
                }
                return;
            }
            int padX = (int)Math.Round(8f * scale);
            int verX = valueColumnX > 0 ? valueColumnX : (int)Math.Round(48f * scale);

            Font font = B3Fonts.ScaledTextPx(11.5f, FontStyle.Regular, scale);
            try
            {
                if (!string.IsNullOrEmpty(left))
                {
                    Size leftSize = TextRenderer.MeasureText(g, left, font,
                        new Size(Width, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    int lw = Math.Max(1, leftSize.Width);
                    TextRenderer.DrawText(g, left, font,
                        new Rectangle(padX, 0, lw + 2, Height),
                        Enabled ? DashboardPalette.Muted : DashboardPalette.DisabledFore,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    if (valueColumnX <= 0)
                    {
                        verX = Math.Max(verX, padX + lw + (int)Math.Round(8f * scale));
                    }
                }
                if (!string.IsNullOrEmpty(right))
                {
                    TextRenderer.DrawText(g, right, font,
                        new Rectangle(verX, 0, Math.Max(1, Width - verX - padX), Height),
                        fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
            finally
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// Header model selector button: bold single-line model base name + down
    /// chevron. Keeps 0.78 contrast when disabled during startup per 04-start.png.
    /// </summary>
    internal sealed class B3ModelButton : Control, IButtonControl
    {
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;

        public DialogResult DialogResult { get; set; }
        internal float LayoutInterpolation;

        public B3ModelButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(182, 28);
        }

        public void NotifyDefault(bool value) { }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        public int MeasureIdealWidth(float scale, int maxWidth)
        {
            float px = 21f + 2f * LayoutInterpolation;
            Font font = B3Fonts.ScaledNumericPx(px, FontStyle.Bold, scale);
            try
            {
                Size sz = UiText.Measure(Text ?? "", font,
                    new Size(10000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int iconW = (int)Math.Round(16f * scale);
                int gap = (int)Math.Round(7f * scale);
                int padR = (int)Math.Round(4f * scale);
                int total = sz.Width + gap + iconW + padR;
                return Math.Max((int)Math.Round(60f * scale), Math.Min(maxWidth, total));
            }
            finally
            {
                font.Dispose();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3model-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3model-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { pointerDown = false; SetPressed(false); }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) { pointerDown = false; pressed = false; hoverT = 0f; pressT = 0f; }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3model-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v) { pressT = UiMotion.Clamp01(v); Invalidate(); });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            if (Enabled && (hoverT > 0.01f || pressT > 0.01f))
            {
                Color bg = UiMotion.Blend(DashboardPalette.WorkspaceBack, DashboardPalette.GhostHoverBack, hoverT);
                if (pressT > 0.01f) bg = UiMotion.Blend(bg, DashboardPalette.GhostPressedBack, pressT);
                using (GraphicsPath path = CardPanel.RoundRectF(new RectangleF(0f, 0f, Width - 0.5f, Height - 0.5f), 4f * scale))
                using (var fill = new SolidBrush(bg))
                {
                    g.FillPath(fill, path);
                }
            }



            // 04-start.png: disabled model heading dims only to 0.78 opacity.
            Color fg = Enabled
                ? DashboardPalette.Ink
                : DashboardPalette.Mix(DashboardPalette.Ink, DashboardPalette.WorkspaceBack, 0.78f);

            float iconSize = (15.5f + 1f * LayoutInterpolation) * scale;
            int gap = (int)Math.Round(7f * scale);
            int maxTextW = Math.Max(10, Width - (int)Math.Round(iconSize) - gap - (int)Math.Round(3f * scale));
            Font font = B3Fonts.ScaledNumericPx(21f + 2f * LayoutInterpolation, FontStyle.Bold, scale);
            try
            {
                Size measured = TextRenderer.MeasureText(g, Text ?? "", font,
                    new Size(10000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int drawW = Math.Min(maxTextW, measured.Width + 2);
                TextRenderer.DrawText(g, Text ?? "", font,
                    new Rectangle(0, 0, drawW, Height), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                float iconX = drawW + gap;
                float iconY = (Height - iconSize) / 2f + 1.5f * scale;
                B3Icons.Draw(g, B3Icon.Down, new RectangleF(iconX, iconY, iconSize, iconSize), fg);
            }
            finally
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// Quantization tag pill (e.g. NVFP4) placed next to B3ModelButton.
    /// </summary>
    internal sealed class B3QuantBadge : Control
    {
        public B3QuantBadge()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            Size = new Size(46, 19);
        }

        public int MeasureIdealWidth(float scale)
        {
            if (string.IsNullOrEmpty(Text)) return 0;
            Font font = B3Fonts.ScaledNumericPx(11f, FontStyle.Bold, scale);
            try
            {
                Size sz = UiText.Measure(Text, font,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return sz.Width + (int)Math.Round(12f * scale);
            }
            finally
            {
                font.Dispose();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(Text)) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float scale = UiScale.For(this);
            RectangleF rect = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
            using (GraphicsPath path = CardPanel.RoundRectF(rect, 4f * scale))
            using (var fill = new SolidBrush(DashboardPalette.ChipBack))
            {
                g.FillPath(fill, path);
            }
            Font font = B3Fonts.ScaledNumericPx(11f, FontStyle.Bold, scale);
            try
            {
                TextRenderer.DrawText(g, Text, font, ClientRectangle, DashboardPalette.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            finally
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// Compact top-right update pill beside the primary Start/Stop button.
    /// Triggers in-app one-click update directly instead of opening a browser.
    /// </summary>
    internal sealed class B3UpdatePill : Control, IButtonControl
    {
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;

        public DialogResult DialogResult { get; set; }

        public B3UpdatePill()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(108, 26);
        }

        public void NotifyDefault(bool value) { }

        public void PerformClick()
        {
            if (Enabled && Visible) OnClick(EventArgs.Empty);
        }

        public int MeasureIdealWidth(float scale)
        {
            if (string.IsNullOrEmpty(Text)) return 0;
            Font font = B3Fonts.ScaledTextPx(11.5f, FontStyle.Bold, scale);
            try
            {
                Size sz = UiText.Measure(Text, font,
                    new Size(320, Math.Max(16, Height)),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int padLeft = (int)Math.Round(10f * scale);
                int iconW = (int)Math.Round(11f * scale);
                int gap = (int)Math.Round(5f * scale);
                int padRight = (int)Math.Round(11f * scale);
                return padLeft + iconW + gap + sz.Width + padRight;
            }
            finally
            {
                font.Dispose();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3upd-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3upd-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pointerDown)
            {
                bool fire = pressed && Enabled && ClientRectangle.Contains(e.Location);
                pointerDown = false;
                SetPressed(false);
                if (fire) OnClick(EventArgs.Empty);
            }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && Enabled)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        private void SetPressed(bool value)
        {
            if (pressed == value) return;
            pressed = value;
            UiMotion.Animate(this, "b3upd-press", pressT, value ? 1f : 0f,
                value ? UiMotion.PressDownMs : UiMotion.PressUpMs, delegate(float v)
            {
                pressT = v;
                Invalidate();
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(Text)) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            float inset = 0.5f;
            RectangleF rect = new RectangleF(inset, inset,
                Math.Max(1f, Width - inset * 2f), Math.Max(1f, Height - inset * 2f));
            float radius = rect.Height / 2f;

            Color baseFill = DashboardPalette.SelectionBack;
            Color hoverFill = DashboardPalette.Mix(DashboardPalette.Accent, baseFill, UiTheme.IsLight ? 0.14f : 0.12f);
            Color fillCol = DashboardPalette.Mix(hoverFill, baseFill, hoverT);
            if (pressT > 0.01f)
            {
                fillCol = DashboardPalette.Mix(DashboardPalette.CardBack, fillCol, 0.18f * pressT);
            }
            Color edgeCol = DashboardPalette.Mix(DashboardPalette.Accent, DashboardPalette.SelectionEdge, 0.35f * hoverT);
            Color inkCol = UiTheme.IsLight ? DashboardPalette.SpeedLive : DashboardPalette.SpeedLive;

            using (GraphicsPath path = CardPanel.RoundRectF(rect, radius))
            using (var fill = new SolidBrush(fillCol))
            using (var pen = new Pen(edgeCol, Math.Max(1f, scale * 0.9f)))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            // Crisp upward arrow icon
            float padLeft = 10f * scale;
            float iconSize = 10f * scale;
            float cx = padLeft + iconSize * 0.5f;
            float cy = Height * 0.5f;
            float half = iconSize * 0.42f;
            using (var arrowPen = new Pen(inkCol, Math.Max(1.3f, 1.45f * scale)))
            {
                arrowPen.StartCap = LineCap.Round;
                arrowPen.EndCap = LineCap.Round;
                arrowPen.LineJoin = LineJoin.Round;
                g.DrawLine(arrowPen, cx, cy + half, cx, cy - half);
                g.DrawLine(arrowPen, cx - half * 0.78f, cy - half * 0.12f, cx, cy - half);
                g.DrawLine(arrowPen, cx + half * 0.78f, cy - half * 0.12f, cx, cy - half);
            }

            int textX = (int)Math.Round(padLeft + iconSize + 5f * scale);
            int padRight = (int)Math.Round(9f * scale);
            Rectangle textRect = new Rectangle(textX, 0, Math.Max(1, Width - textX - padRight), Height);
            Font font = B3Fonts.ScaledTextPx(11.5f, FontStyle.Bold, scale);
            try
            {
                TextRenderer.DrawText(g, Text, font, textRect, inkCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            finally
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// Bottom-left API endpoint copy button: link icon + URL + copy icon.
    /// Single unified hit target; copies ServerEndpoint.ApiBaseUrl only.
    /// </summary>
    internal sealed class B3AddressButton : Control, IButtonControl
    {
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;

        public DialogResult DialogResult { get; set; }

        public B3AddressButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.Link;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(182, 26);
        }

        public void NotifyDefault(bool value) { }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        public int MeasureIdealWidth(float scale)
        {
            Font font = B3Fonts.ScaledNumericPx(12f, FontStyle.Regular, scale);
            try
            {
                Size sz = UiText.Measure(Text ?? "", font,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return (int)Math.Round((4f + 15f + 7f + 7f + 13f + 6f) * scale) + sz.Width;
            }
            finally
            {
                font.Dispose();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3addr-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3addr-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { pointerDown = false; SetPressed(false); }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3addr-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v) { pressT = UiMotion.Clamp01(v); Invalidate(); });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            if (Enabled && (hoverT > 0.01f || pressT > 0.01f))
            {
                Color bg = UiMotion.Blend(DashboardPalette.WorkspaceBack, DashboardPalette.GhostHoverBack, hoverT);
                if (pressT > 0.01f) bg = UiMotion.Blend(bg, DashboardPalette.GhostPressedBack, pressT);
                using (GraphicsPath path = CardPanel.RoundRectF(new RectangleF(0f, 0f, Width - 0.5f, Height - 0.5f), 4f * scale))
                using (var fill = new SolidBrush(bg))
                {
                    g.FillPath(fill, path);
                }
            }



            Color fg = hoverT > 0.01f
                ? UiMotion.Blend(DashboardPalette.Text, DashboardPalette.Ink, hoverT * 0.65f)
                : DashboardPalette.Text;

            float padX = 4f * scale;
            float linkSize = 15f * scale;
            float copySize = 13f * scale;
            B3Icons.Draw(g, B3Icon.Link, new RectangleF(padX, (Height - linkSize) / 2f, linkSize, linkSize), fg);

            int textX = (int)Math.Round(padX + linkSize + 7f * scale);
            int maxTextW = Math.Max(1, Width - textX - (int)Math.Round(copySize + 13f * scale));
            Font font = B3Fonts.ScaledNumericPx(12f, FontStyle.Regular, scale);
            try
            {
                Size sz = TextRenderer.MeasureText(g, Text ?? "", font,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int drawW = Math.Min(maxTextW, sz.Width + 2);
                TextRenderer.DrawText(g, Text ?? "", font,
                    new Rectangle(textX, 0, drawW, Height), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                float copyX = textX + drawW + 6f * scale;
                B3Icons.Draw(g, B3Icon.Copy, new RectangleF(copyX, (Height - copySize) / 2f, copySize, copySize),
                    hoverT > 0.01f ? fg : DashboardPalette.Muted);
            }
            finally
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// B3 settings toggle switch (30x18 pill + inline On/Off label).
    /// Supports immediate initial state and spring interaction without double-firing.
    /// </summary>
    internal sealed class B3ToggleSwitch : Control
    {
        private bool isChecked;
        private float toggleT;
        private float hoverT;
        private float pressT;
        private bool pointerDown;
        private string onLabel = "开启";
        private string offLabel = "关闭";
        internal bool ShowStateLabel = true;
        internal bool UseFullSizeTrack;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return isChecked; }
            set { SetChecked(value, false, false); }
        }

        public void SetLabels(string onText, string offText)
        {
            onLabel = onText ?? "开启";
            offLabel = offText ?? "关闭";
            Invalidate();
        }

        public void SetCheckedSilent(bool value)
        {
            SetChecked(value, false, false);
        }

        private void AnimatePress(bool down)
        {
            UiMotion.Animate(this, "b3toggle-press", pressT, down ? 1f : 0f,
                down ? 85 : 130, delegate(float v)
                {
                    pressT = UiMotion.Clamp01(v);
                    Invalidate();
                });
        }

        private void SetChecked(bool value, bool animate, bool raiseEvent)
        {
            if (isChecked == value)
            {
                if (!animate)
                {
                    UiMotion.Stop(this, "b3toggle");
                    toggleT = value ? 1f : 0f;
                    Invalidate();
                }
                return;
            }
            isChecked = value;
            if (animate && UiMotion.CanAnimate(this))
            {
                UiMotion.Spring(this, "b3toggle", toggleT, value ? 1f : 0f, 0.20f, 0.88f,
                    delegate(float v)
                    {
                        toggleT = UiMotion.Clamp01(v);
                        Invalidate();
                    });
            }
            else
            {
                UiMotion.Stop(this, "b3toggle");
                toggleT = value ? 1f : 0f;
                Invalidate();
            }
            if (raiseEvent && CheckedChanged != null)
            {
                CheckedChanged(this, EventArgs.Empty);
            }
        }

        public B3ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(72, 24);
        }

        public int MeasureIdealWidth(float scale)
        {
            if (!ShowStateLabel)
            {
                return (int)Math.Round(42f * scale);
            }
            Font font = B3Fonts.CachedTextPx(12.5f, FontStyle.Regular, scale);
            int onW = UiText.Measure(onLabel, font, new Size(500, Height),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int offW = UiText.Measure(offLabel, font, new Size(500, Height),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int labelW = Math.Max(onW, offW);
            return (int)Math.Round(((UseFullSizeTrack ? 38f : 30f) + 9f + 6f) * scale) + labelW;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3toggle-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            AnimatePress(false);
            UiMotion.Animate(this, "b3toggle-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                AnimatePress(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool toggle = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            AnimatePress(false);
            if (toggle)
            {
                SetChecked(!isChecked, true, true);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
                AnimatePress(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                SetChecked(!isChecked, UiMotion.Enabled, true);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                pointerDown = false;
                hoverT = 0f;
                pressT = 0f;
                UiMotion.Stop(this, "b3toggle-press");
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(DashboardPalette.CardBack);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            bool compactTrack = ShowStateLabel && !UseFullSizeTrack;
            float trackW = (compactTrack ? 30f : 38f) * scale;
            float trackH = (compactTrack ? 18f : 21f) * scale;
            float gap = 9f * scale;
            float padX = 2f * scale;
            float trackX = ShowStateLabel ? padX : (Width - trackW) / 2f;
            float trackY = (Height - trackH) / 2f;

            float t = UiMotion.Clamp01(toggleT);
            float h = Enabled ? UiMotion.Clamp01(hoverT) : 0f;
            Color offTrack = Enabled
                ? UiMotion.Blend(DashboardPalette.ToggleOffTrack, DashboardPalette.ToggleOffTrackHover, h)
                : DashboardPalette.DisabledTrack;
            Color onTrack = Enabled
                ? UiMotion.Blend(DashboardPalette.PrimaryFill, DashboardPalette.PrimaryHoverBack, h * 0.55f)
                : DashboardPalette.DisabledAccent;
            Color trackColor = UiMotion.Blend(offTrack, onTrack, t);

            RectangleF track = new RectangleF(trackX, trackY, trackW, trackH);
            using (GraphicsPath tp = CardPanel.RoundRectF(track, trackH / 2f))
            {
                using (var tf = new SolidBrush(trackColor))
                    g.FillPath(tf, tp);
                if (t < 0.99f)
                {
                    Color baseEdge = Enabled
                        ? UiMotion.Blend(DashboardPalette.ToggleOffEdge, DashboardPalette.ToggleOffEdgeHover, h)
                        : DashboardPalette.Line;
                    int edgeAlpha = (int)Math.Round(255f * (1f - t));
                    if (edgeAlpha > 4)
                    {
                        using (var pen = new Pen(Color.FromArgb(edgeAlpha, baseEdge), Math.Max(1f, scale)))
                            g.DrawPath(pen, tp);
                    }
                }
            }

            float knobD = (compactTrack ? 13f : 15f) * scale;
            float knobInset = (trackH - knobD) / 2f;
            float stretch = Enabled ? (compactTrack ? 2.6f : 3.2f) * scale * pressT : 0f;
            float knobW = knobD + stretch;
            float travel = Math.Max(0f, trackW - knobW - knobInset * 2f);
            float knobX = trackX + knobInset + travel * t;
            float knobY = trackY + knobInset;
            Color offKnob = Enabled
                ? UiMotion.Blend(DashboardPalette.ToggleOffKnob, DashboardPalette.ToggleOffKnobHover, h)
                : (ShowStateLabel ? DashboardPalette.DisabledFore : DashboardPalette.Mix(DashboardPalette.Muted, DashboardPalette.CardBack, 0.55f));
            Color onKnob = Enabled ? DashboardPalette.ToggleOnKnob : DashboardPalette.Mix(DashboardPalette.Ink, DashboardPalette.CardBack, 0.55f);
            Color knobColor = UiMotion.Blend(offKnob, onKnob, t);
            using (var kb = new SolidBrush(knobColor))
            {
                if (stretch > 0.1f)
                {
                    using (GraphicsPath kp = CardPanel.RoundRectF(new RectangleF(knobX, knobY, knobW, knobD), knobD * 0.5f))
                        g.FillPath(kb, kp);
                }
                else
                {
                    g.FillEllipse(kb, knobX, knobY, knobD, knobD);
                }
            }

            if (ShowStateLabel)
            {
                string stateText = isChecked ? onLabel : offLabel;
                Color textColor = !Enabled
                    ? DashboardPalette.DisabledFore
                    : (isChecked ? DashboardPalette.Accent : DashboardPalette.Muted);
                Font font = B3Fonts.CachedTextPx(12.5f, FontStyle.Regular, scale);
                int textX = (int)Math.Round(trackX + trackW + gap);
                TextRenderer.DrawText(g, stateText, font,
                    new Rectangle(textX, 0, Math.Max(1, Width - textX), Height), textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            B3Focus.Paint(g, Focused, ShowFocusCues, new RectangleF(0f, 0f, Width, Height), 5f * scale, scale);
        }
    }

    /// <summary>
    /// B3 segmented picker matching .prefs .pick in 06-settings.png.
    /// Keeps the selected segment subtly visible even when disabled.
    /// </summary>
    internal sealed class B3SegmentedPicker : Control
    {
        private string[] labels;
        private int selectedIndex;
        private int hoverIndex = -1;
        private bool pointerDown;
        private int downIndex = -1;
        private bool pillAnimating;
        private float pillFromX;
        private float pillFromW;
        private float pillTargetX;
        private float pillTargetW;
        private float pillCurrentX;
        private float pillCurrentW;
        private float hoverT;

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set { SetSelected(value, true); }
        }

        public B3SegmentedPicker(params string[] options)
        {
            labels = options != null && options.Length > 0 ? (string[])options.Clone() : new[] { "" };
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.RadioButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(180, 32);
        }

        public void SetLabels(params string[] options)
        {
            if (options == null || options.Length == 0) return;
            labels = (string[])options.Clone();
            if (selectedIndex >= labels.Length) selectedIndex = labels.Length - 1;
            StopPillMotion();
            Invalidate();
        }

        private void StopPillMotion()
        {
            pillAnimating = false;
            UiMotion.Stop(this, "b3seg-pill");
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            StopPillMotion();
            base.OnSizeChanged(e);
        }

        public void SetSelected(int index, bool raiseEvent)
        {
            int next = Math.Max(0, Math.Min(labels.Length - 1, index));
            if (selectedIndex == next) return;
            int previous = selectedIndex;
            selectedIndex = next;
            if (UiMotion.CanAnimate(this) && Width > 4 && Height > 4)
            {
                float scale = UiScale.For(this);
                RectangleF[] rects = SegmentRects(scale);
                if (previous >= 0 && previous < rects.Length && next >= 0 && next < rects.Length)
                {
                    pillFromX = pillAnimating ? pillCurrentX : rects[previous].X;
                    pillFromW = pillAnimating ? pillCurrentW : rects[previous].Width;
                    pillTargetX = rects[next].X;
                    pillTargetW = rects[next].Width;
                    pillCurrentX = pillFromX;
                    pillCurrentW = pillFromW;
                    pillAnimating = true;
                    UiMotion.Spring(this, "b3seg-pill", 0f, 1f, 0.22f, 0.88f, delegate(float progress)
                    {
                        pillCurrentX = pillFromX + (pillTargetX - pillFromX) * progress;
                        pillCurrentW = Math.Max(4f, pillFromW + (pillTargetW - pillFromW) * progress);
                        if (Math.Abs(1f - progress) <= 0.002f &&
                            Math.Abs(pillCurrentX - pillTargetX) <= 0.35f)
                        {
                            pillAnimating = false;
                            pillCurrentX = pillTargetX;
                            pillCurrentW = pillTargetW;
                        }
                        Invalidate();
                    });
                }
            }
            else
            {
                StopPillMotion();
            }
            Invalidate();
            if (raiseEvent && SelectedIndexChanged != null)
            {
                SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public int MeasureIdealWidth(float scale)
        {
            Font font = B3Fonts.CachedTextPx(12f, FontStyle.Bold, scale);
            int pad = (int)Math.Round(3f * scale);
            int gap = (int)Math.Round(2f * scale);
            int segPad = (int)Math.Round(20f * scale);
            int total = pad * 2 + gap * Math.Max(0, labels.Length - 1);
            for (int i = 0; i < labels.Length; i++)
            {
                Size sz = UiText.Measure(labels[i] ?? "", font,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                total += sz.Width + segPad;
            }
            return total;
        }

        private RectangleF[] SegmentRects(float scale)
        {
            int count = labels.Length;
            RectangleF[] rects = new RectangleF[count];
            float pad = 3f * scale;
            float gap = 2f * scale;
            float availW = Math.Max(1f, Width - pad * 2f - gap * Math.Max(0, count - 1));
            float segH = Math.Max(1f, Height - pad * 2f);

            // Proportional width based on measured label widths so "English" or
            // "最小化到托盘" never clips when paired with a short option.
            float[] weights = new float[count];
            float weightSum = 0f;
            Font font = B3Fonts.CachedTextPx(12f, FontStyle.Bold, scale);
            float segPad = 14f * scale;
            for (int i = 0; i < count; i++)
            {
                Size sz = UiText.Measure(labels[i] ?? "", font,
                    new Size(1000, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                weights[i] = Math.Max(20f * scale, sz.Width + segPad);
                weightSum += weights[i];
            }

            float x = pad;
            for (int i = 0; i < count; i++)
            {
                float w = weightSum > 0f ? availW * weights[i] / weightSum : availW / count;
                if (i == count - 1) w = Math.Max(1f, Width - pad - x);
                rects[i] = new RectangleF(x, pad, Math.Max(1f, w), segH);
                x += w + gap;
            }
            return rects;
        }

        private int HitSegment(Point pt)
        {
            RectangleF[] rects = SegmentRects(UiScale.For(this));
            for (int i = 0; i < rects.Length; i++)
            {
                if (rects[i].Contains(pt)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next = Enabled ? HitSegment(e.Location) : -1;
            if (next != hoverIndex)
            {
                bool hadHover = hoverIndex >= 0 && hoverIndex != selectedIndex;
                hoverIndex = next;
                bool hasHover = hoverIndex >= 0 && hoverIndex != selectedIndex;
                if (hasHover != hadHover)
                {
                    UiMotion.Animate(this, "b3seg-hover", hoverT, hasHover ? 1f : 0f,
                        hasHover ? UiMotion.HoverInMs : UiMotion.HoverOutMs, delegate(float v)
                        {
                            hoverT = v;
                            Invalidate();
                        });
                }
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            downIndex = -1;
            if (hoverIndex != -1)
            {
                hoverIndex = -1;
                UiMotion.Animate(this, "b3seg-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                downIndex = HitSegment(e.Location);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled && pointerDown)
            {
                int upIndex = HitSegment(e.Location);
                if (upIndex >= 0 && upIndex == downIndex)
                {
                    SetSelected(upIndex, true);
                }
            }
            pointerDown = false;
            downIndex = -1;
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { pointerDown = false; downIndex = -1; }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Left)
            {
                SetSelected(Math.Max(0, selectedIndex - 1), true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right)
            {
                SetSelected(Math.Min(labels.Length - 1, selectedIndex + 1), true);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SetSelected((selectedIndex + 1) % labels.Length, true);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                hoverIndex = -1;
                hoverT = 0f;
                pointerDown = false;
                downIndex = -1;
                StopPillMotion();
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Page-level pickers must let the shared backdrop show through so
            // the rounded track never sits on a flat rectangular color patch.
            if (Parent is CardPanel)
            {
                e.Graphics.Clear(DashboardPalette.CardBack);
                return;
            }
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            RectangleF outer = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
            Color trackBg = Enabled
                ? DashboardPalette.TableHeader
                : DashboardPalette.Mix(DashboardPalette.Track, DashboardPalette.CardBack, 0.6f);
            using (GraphicsPath op = CardPanel.RoundRectF(outer, 7f * scale))
            using (var ofill = new SolidBrush(trackBg))
            {
                g.FillPath(ofill, op);
            }

            RectangleF[] rects = SegmentRects(scale);
            Font normalF = B3Fonts.CachedTextPx(12f, FontStyle.Regular, scale);
            Font activeF = B3Fonts.CachedTextPx(12f, FontStyle.Bold, scale);

            // Paint hover highlight behind non-selected hovered segment.
            if (Enabled && hoverIndex >= 0 && hoverIndex < rects.Length && hoverIndex != selectedIndex && hoverT > 0.01f)
            {
                Color hoverFill = UiMotion.Blend(trackBg, DashboardPalette.Mix(DashboardPalette.Ink, trackBg, 0.06f), hoverT);
                using (GraphicsPath hp = CardPanel.RoundRectF(rects[hoverIndex], 5f * scale))
                using (var hfill = new SolidBrush(hoverFill))
                {
                    g.FillPath(hfill, hp);
                }
            }

            // Paint spring-animated selected capsule pill smoothly across proportional widths.
            if (selectedIndex >= 0 && selectedIndex < rects.Length)
            {
                RectangleF selRect = rects[selectedIndex];
                RectangleF pillRect = pillAnimating
                    ? new RectangleF(pillCurrentX, selRect.Y, Math.Max(4f, pillCurrentW), selRect.Height)
                    : selRect;
                Color pillBg = Enabled
                    ? (UiTheme.IsLight
                        ? DashboardPalette.ButtonBack
                        : DashboardPalette.Mix(DashboardPalette.PrimaryFill, DashboardPalette.ButtonBack, 0.16f))
                    : DashboardPalette.Mix(DashboardPalette.ButtonBack, DashboardPalette.CardBack, 0.65f);
                using (GraphicsPath pp = CardPanel.RoundRectF(pillRect, 5f * scale))
                using (var pfill = new SolidBrush(pillBg))
                {
                    g.FillPath(pfill, pp);
                    if (Enabled)
                    {
                        Color pillEdge = UiTheme.IsLight
                            ? DashboardPalette.Stroke
                            : DashboardPalette.Mix(DashboardPalette.PrimaryFill, DashboardPalette.Stroke, 0.34f);
                        using (var pedge = new Pen(pillEdge, Math.Max(1f, scale * 0.9f)))
                        {
                            g.DrawPath(pedge, pp);
                        }
                    }
                }
            }

            for (int i = 0; i < labels.Length; i++)
            {
                bool isSel = i == selectedIndex;
                Color fg;
                if (!Enabled)
                {
                    fg = isSel
                        ? DashboardPalette.Mix(DashboardPalette.Accent, DashboardPalette.Muted, 0.35f)
                        : DashboardPalette.DisabledFore;
                }
                else
                {
                    fg = isSel ? DashboardPalette.Accent : DashboardPalette.Text;
                }

                Rectangle ir = Rectangle.Round(rects[i]);
                TextRenderer.DrawText(g, labels[i] ?? "", isSel ? activeF : normalF, ir, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            B3Focus.Paint(g, Focused, ShowFocusCues, outer, 7f * scale, scale);
        }
    }

    /// <summary>
    /// B3-III sidebar collapse button placed at the top-left of the main window
    /// (32x32 logical px). A rounded panel glyph with a vertical divider; the
    /// left pane is filled while the sidebar is expanded and unfilled when
    /// collapsed. Neutral hover surface, independent focus ring, Enter/Space
    /// toggle exactly once.
    /// </summary>
    internal sealed class B3SidebarToggle : Control, IButtonControl
    {
        private bool expanded = true;
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;

        public DialogResult DialogResult { get; set; }

        internal bool Expanded
        {
            get { return expanded; }
            set
            {
                if (expanded == value) return;
                expanded = value;
                Invalidate();
            }
        }

        public B3SidebarToggle()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(32, 32);
        }

        public void NotifyDefault(bool value)
        {
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3sidebar-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (CanFocus) Focus();
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
                SetPressed(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3sidebar-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                pointerDown = false;
                pressed = false;
                UiMotion.Stop(this, "b3sidebar-hover");
                UiMotion.Stop(this, "b3sidebar-press");
                hoverT = 0f;
                pressT = 0f;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3sidebar-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v)
                {
                    pressT = UiMotion.Clamp01(v);
                    Invalidate();
                });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.SidebarBack);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            RectangleF rect = new RectangleF(0f, 0f, Math.Max(1f, Width - 0.5f), Math.Max(1f, Height - 0.5f));
            float hover = Enabled ? hoverT : 0f;
            float press = Enabled ? pressT : 0f;
            if (hover > 0.01f || press > 0.01f)
            {
                Color neutral = DashboardPalette.NavHoverBack;
                int alpha = (int)Math.Round(255 * Math.Min(1f, hover * 0.92f + press * 0.12f));
                if (alpha > 0)
                {
                    using (GraphicsPath hp = CardPanel.RoundRectF(rect, 4f * scale))
                    using (var fill = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), neutral)))
                    {
                        g.FillPath(fill, hp);
                    }
                }
            }



            Color fg = !Enabled
                ? DashboardPalette.DisabledFore
                : (hover > 0.01f ? UiMotion.Blend(DashboardPalette.Text, DashboardPalette.Ink, hover) : DashboardPalette.Text);

            // 15x13 logical sidebar glyph centered in the 32x32 hit target.
            float gw = 15f * scale;
            float gh = 13f * scale;
            float gx = (Width - gw) / 2f;
            float gy = (Height - gh) / 2f;
            RectangleF glyph = new RectangleF(gx, gy, gw, gh);
            float radius = 2.5f * scale;
            float dividerX = gx + gw * 0.355f;
            using (GraphicsPath outline = CardPanel.RoundRectF(glyph, radius))
            {
                if (expanded)
                {
                    GraphicsState state = g.Save();
                    try
                    {
                        g.SetClip(new RectangleF(gx, gy, dividerX - gx, gh), CombineMode.Intersect);
                        using (GraphicsPath inner = CardPanel.RoundRectF(new RectangleF(gx + 1.5f * scale, gy + 1.5f * scale,
                            Math.Max(1f, gw - 3f * scale), Math.Max(1f, gh - 3f * scale)), Math.Max(1f, radius - 1.2f * scale)))
                        using (var fill = new SolidBrush(Color.FromArgb(70, fg)))
                        {
                            g.FillPath(fill, inner);
                        }
                    }
                    finally { g.Restore(state); }
                }
                using (var pen = new Pen(fg, Math.Max(1f, 1.25f * scale)))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPath(pen, outline);
                    g.DrawLine(pen,
                        dividerX, gy + 0.8f * scale,
                        dividerX, gy + gh - 0.8f * scale);
                }
            }
            B3Focus.Paint(g, Focused, ShowFocusCues, rect, 4f * scale, scale);
        }
    }

    /// <summary>
    /// Sidebar or compact header thumbtack button toggling main-window always-on-top.
    /// Does not steal focus on mouse click; supports Space/Enter via keyboard.
    /// </summary>
    internal sealed class B3PinButton : Control, IButtonControl
    {
        private bool pinned;
        private bool onSidebar;
        private bool pressed;
        private bool pointerDown;
        private float hoverT;
        private float pressT;

        public DialogResult DialogResult { get; set; }

        internal bool OnSidebar
        {
            get { return onSidebar; }
            set
            {
                if (onSidebar == value) return;
                onSidebar = value;
                Invalidate();
            }
        }

        internal bool Pinned
        {
            get { return pinned; }
            set
            {
                if (pinned == value) return;
                pinned = value;
                Invalidate();
            }
        }

        public B3PinButton()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(32, 32);
        }

        public void NotifyDefault(bool value)
        {
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (Enabled)
            {
                UiMotion.Animate(this, "b3pin-hover", hoverT, 1f, UiMotion.HoverInMs, delegate(float v)
                {
                    hoverT = v;
                    Invalidate();
                });
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                // Intentionally do not call Focus() so clicking the pin button
                // never steals keyboard focus from an active editor or control.
                pointerDown = true;
                SetPressed(true);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pointerDown) SetPressed(ClientRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool trigger = e.Button == MouseButtons.Left && Enabled && pointerDown &&
                ClientRectangle.Contains(e.Location);
            pointerDown = false;
            SetPressed(false);
            Capture = false;
            if (trigger)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                pointerDown = false;
                SetPressed(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerDown = false;
            SetPressed(false);
            UiMotion.Animate(this, "b3pin-hover", hoverT, 0f, UiMotion.HoverOutMs, delegate(float v)
            {
                hoverT = v;
                Invalidate();
            });
            base.OnMouseLeave(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                UiMotion.WithKeyboardTrigger(PerformClick);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                pointerDown = false;
                pressed = false;
                UiMotion.Stop(this, "b3pin-hover");
                UiMotion.Stop(this, "b3pin-press");
                hoverT = 0f;
                pressT = 0f;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void SetPressed(bool next)
        {
            if (pressed == next) return;
            pressed = next;
            UiMotion.Animate(this, "b3pin-press", pressT, next ? 1f : 0f,
                next ? UiMotion.PressDownMs : UiMotion.PressUpMs,
                delegate(float v)
                {
                    pressT = UiMotion.Clamp01(v);
                    Invalidate();
                });
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this,
                onSidebar ? DashboardPalette.SidebarBack : DashboardPalette.WorkspaceBack);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float scale = UiScale.For(this);
            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f));
            float radius = 6f * scale;
            float hover = Enabled ? hoverT : 0f;
            float press = Enabled ? pressT : 0f;

            // Keep the full hit target around a shallower sidebar button.
            if (onSidebar) rect.Inflate(0f, -3f * scale);
            if (onSidebar && !pinned)
            {
                using (GraphicsPath hp = CardPanel.RoundRectF(rect, radius))
                using (var fill = new SolidBrush(Color.FromArgb(18, DashboardPalette.Muted)))
                using (var edge = new Pen(Color.FromArgb(115, DashboardPalette.Line), 1f))
                {
                    g.FillPath(fill, hp);
                    g.DrawPath(edge, hp);
                }
            }
            if (pinned)
            {
                int baseAlpha = UiTheme.IsLight ? 26 : 36;
                int fillAlpha = Math.Min(255, baseAlpha + (int)Math.Round(hover * 18f + press * 14f));
                int borderAlpha = UiTheme.IsLight ? 80 : 96;
                using (GraphicsPath hp = CardPanel.RoundRectF(rect, radius))
                using (var fill = new SolidBrush(Color.FromArgb(fillAlpha, DashboardPalette.Accent)))
                using (var border = new Pen(Color.FromArgb(borderAlpha, DashboardPalette.Accent), 1f))
                {
                    g.FillPath(fill, hp);
                    g.DrawPath(border, hp);
                }
            }
            else if (hover > 0.01f || press > 0.01f)
            {
                Color neutral = DashboardPalette.NavHoverBack;
                int alpha = (int)Math.Round(255 * Math.Min(1f, hover * 0.92f + press * 0.12f));
                if (alpha > 0)
                {
                    using (GraphicsPath hp = CardPanel.RoundRectF(rect, radius))
                    using (var fill = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), neutral)))
                    {
                        g.FillPath(fill, hp);
                    }
                }
            }

            if (Focused && ShowFocusCues)
            {
                RectangleF focusRect = RectangleF.Inflate(rect, -1.0f * scale, -1.0f * scale);
                using (GraphicsPath fp = CardPanel.RoundRectF(focusRect, Math.Max(2f, radius - 1f * scale)))
                using (var fpen = new Pen(DashboardPalette.Accent, Math.Max(1.0f, 1.2f * scale)))
                {
                    g.DrawPath(fpen, fp);
                }
            }

            Color fg = !Enabled
                ? DashboardPalette.DisabledFore
                : (pinned
                    ? DashboardPalette.Accent
                    : (hover > 0.01f
                        ? UiMotion.Blend(DashboardPalette.Text, DashboardPalette.Ink, hover)
                        : DashboardPalette.Text));

            float iconCenter = Width / 2f;
            if (onSidebar)
            {
                string caption = pinned ? UiLanguage.T("已置顶", "Pinned") : UiLanguage.T("置顶", "Pin");
                const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
                using (Font font = B3Fonts.ScaledTextPx(11.5f, FontStyle.Regular, scale))
                {
                    int textWidth = TextRenderer.MeasureText(g, caption, font, new Size(Width, Height), flags).Width;
                    float captionGap = 4f * scale;
                    iconCenter = (Width - textWidth - captionGap) / 2f;
                    int x = (int)Math.Round(iconCenter + 7f * scale + captionGap);
                    TextRenderer.DrawText(g, caption, font, new Rectangle(x, 0, textWidth, Height), fg, flags);
                }
                scale *= 0.9f;
            }

            float stroke = Math.Max(1.25f, 1.45f * scale);
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(iconCenter, Height / 2f);
                g.RotateTransform(pinned ? 0f : 42f);
                float u = scale;
                // Cap (top bar), waisted barrel, flange collar, and needle.
                using (var path = new GraphicsPath())
                {
                    path.AddPolygon(new[]
                    {
                        new PointF(-3.2f * u, -6.6f * u),
                        new PointF(3.2f * u, -6.6f * u),
                        new PointF(2.8f * u, -5.0f * u),
                        new PointF(2.1f * u, -4.6f * u),
                        new PointF(2.4f * u, -0.8f * u),
                        new PointF(4.6f * u, 1.2f * u),
                        new PointF(4.6f * u, 2.2f * u),
                        new PointF(-4.6f * u, 2.2f * u),
                        new PointF(-4.6f * u, 1.2f * u),
                        new PointF(-2.4f * u, -0.8f * u),
                        new PointF(-2.1f * u, -4.6f * u),
                        new PointF(-2.8f * u, -5.0f * u)
                    });
                    if (pinned)
                    {
                        using (var fill = new SolidBrush(fg))
                        {
                            g.FillPath(fill, path);
                        }
                    }
                    using (var pen = new Pen(fg, stroke))
                    {
                        pen.LineJoin = LineJoin.Round;
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawPath(pen, path);
                        g.DrawLine(pen, 0f, 2.2f * u, 0f, 6.8f * u);
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }
        }
    }
}
