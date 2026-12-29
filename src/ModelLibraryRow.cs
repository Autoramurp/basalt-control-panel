using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A model family card drawn on one surface to stay crisp at 200% DPI.
    /// Row 1: clickable model/family title + status/fit badge on the right.
    /// Row 2: concise specification & context limit + short fit reason.
    /// Row 3: quantization selector (only for multi-variant families) or static
    ///        quantization label + package size + compact source link; right: action button.
    /// </summary>
    internal sealed class ModelLibraryRow : CardPanel
    {
        internal readonly ModelFamilyGroup Group;
        internal ModelCatalogEntry Entry;
        internal readonly FlatButton Action;
        internal readonly FlatButton VariantButton;
        internal event EventHandler SourceClicked;
        internal event EventHandler DetailsClicked;
        internal event EventHandler VariantRequested;

        private RectangleF sourceBounds;
        private RectangleF titleBounds;
        private bool hoverSource;
        private bool hoverTitle;

        private string statusText = "";
        private Color statusColor = Color.FromArgb(142, 156, 171);
        private string fitBadgeText = "";
        private Color fitBadgeColor = Color.FromArgb(142, 156, 171);
        private string fitReasonText = "";
        private string extraNoteText = "";
        private bool showVariantSelector;

        internal Rectangle TitleHitBounds
        {
            get { return Rectangle.Round(titleBounds); }
        }

        internal Rectangle SourceHitBounds
        {
            get { return Rectangle.Round(sourceBounds); }
        }

        internal ModelLibraryRow(ModelCatalogEntry entry)
            : this(WrapSingle(entry))
        {
        }

        internal ModelLibraryRow(ModelFamilyGroup group)
        {
            Group = group;
            Entry = group.SelectedEntry;
            B3Style = true;
            Size = new Size(650, 92);
            Radius = 9;

            Action = new FlatButton();
            Action.Text = UiLanguage.T("下载", "Download");
            Action.Location = new Point(494, 46);
            Action.Size = new Size(132, 28);
            Action.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Action.B3Variant = B3ButtonVariant.Secondary;
            Action.BackColor = Color.Transparent;
            Action.Cursor = Cursors.Hand;
            Controls.Add(Action);

            VariantButton = new FlatButton();
            VariantButton.Text = "";
            VariantButton.B3Variant = B3ButtonVariant.Secondary;
            VariantButton.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            VariantButton.BackColor = Color.Transparent;
            VariantButton.Cursor = Cursors.Hand;
            VariantButton.OpenOnDownKey = true;
            VariantButton.Visible = group.HasMultipleVariants;
            showVariantSelector = group.HasMultipleVariants;
            VariantButton.Click += delegate
            {
                if (VariantRequested != null) VariantRequested(this, EventArgs.Empty);
            };
            VariantButton.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                // Enter/Space already go through FlatButton.OnKeyDown -> PerformClick -> Click
                // (which raises VariantRequested). Only handle Down here so one key press
                // never opens two popups in a row.
                if (e.KeyCode == Keys.Down)
                {
                    if (VariantRequested != null) VariantRequested(this, EventArgs.Empty);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            Controls.Add(VariantButton);

            SyncFromGroup();
            PositionControls();
        }

        private static ModelFamilyGroup WrapSingle(ModelCatalogEntry entry)
        {
            var g = new ModelFamilyGroup(
                (entry.IsCommunity ? "community" : "official") + "|" + entry.Publisher + "|" + entry.Key,
                entry.IsCommunity,
                entry.Publisher,
                entry.Key,
                entry.DisplayName);
            g.Variants.Add(entry);
            return g;
        }

        internal void SyncFromGroup()
        {
            Entry = Group.SelectedEntry;
            showVariantSelector = Group.HasMultipleVariants;
            if (VariantButton != null)
            {
                VariantButton.Visible = showVariantSelector;
                if (showVariantSelector && Entry != null)
                {
                    VariantButton.Text = Entry.EffectiveVariantLabel + "  ▾";
                    VariantButton.AccessibleName = UiLanguage.T(
                        "选择量化版本，当前：" + Entry.EffectiveVariantLabel,
                        "Select quantization, current: " + Entry.EffectiveVariantLabel);
                }
            }
            PositionControls();
            Invalidate();
        }

        private float LayoutScale()
        {
            float scale = UiScale.For(this);
            return scale > 0.05f ? scale : 1f;
        }

        internal int PreferredHeightForWidth(int width)
        {
            return (int)Math.Round(90f * LayoutScale());
        }

        private void PositionControls()
        {
            float scale = LayoutScale();
            if (Action != null)
            {
                int actionW = (int)Math.Round(124f * scale);
                int actionH = (int)Math.Round(28f * scale);
                int textW = UiText.Measure(Action.Text ?? "", Action.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                actionW = Math.Max(actionW, Math.Min((int)Math.Round(152f * scale), textW + (int)Math.Round(24f * scale)));
                if (Action.Width != actionW || Action.Height != actionH)
                    Action.Size = new Size(actionW, actionH);
                int rightMargin = (int)Math.Round(16f * scale);
                int y = (int)Math.Round(50f * scale);
                int x = Math.Max(0, Width - rightMargin - actionW);
                if (Action.Left != x || Action.Top != y)
                    Action.Location = new Point(x, y);
            }

            if (VariantButton != null && showVariantSelector)
            {
                int left = (int)Math.Round(16f * scale);
                int y = (int)Math.Round(53f * scale);
                int h = (int)Math.Round(24f * scale);
                int maxAllowed = Action != null
                    ? Math.Max((int)Math.Round(132f * scale), Action.Left - left - (int)Math.Round(84f * scale))
                    : (int)Math.Round(240f * scale);
                int measured = UiText.Measure(VariantButton.Text ?? "", VariantButton.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                int w = Math.Max((int)Math.Round(96f * scale),
                    Math.Min(Math.Min((int)Math.Round(240f * scale), maxAllowed), measured + (int)Math.Round(42f * scale)));
                if (VariantButton.Left != left || VariantButton.Top != y ||
                    VariantButton.Width != w || VariantButton.Height != h)
                {
                    VariantButton.SetBounds(left, y, w, h);
                }
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PositionControls();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hoverSource = false;
            hoverTitle = false;
            Cursor = Cursors.Default;
            Invalidate();
            base.OnMouseLeave(e);
        }

        internal void SetStatus(string text, Color color)
        {
            statusText = text ?? "";
            statusColor = color;
            Invalidate();
        }

        internal void SetFitInfo(string badgeText, Color badgeColor, string reasonText, string extraNote = "")
        {
            fitBadgeText = badgeText ?? "";
            fitBadgeColor = badgeColor;
            fitReasonText = reasonText ?? "";
            extraNoteText = extraNote ?? "";
            PositionControls();
            Invalidate();
        }

        private static string CompactSourceLabel(string repository)
        {
            string repo = (repository ?? "").Trim();
            if (repo.Length == 0) return "huggingface.co ↗";
            int slash = repo.IndexOf('/');
            string owner = slash > 0 ? repo.Substring(0, slash).Trim() : repo;
            if (owner.Length == 0) owner = repo;
            return slash > 0
                ? "huggingface.co/" + owner + "/… ↗"
                : "huggingface.co/" + owner + " ↗";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Entry == null) return;

            Graphics g = e.Graphics;
            float scale = Math.Max(1f, UiScale.For(this));
            float left = 16f * scale;
            float right = Width - 16f * scale;
            float titleY = 9f * scale;
            float descY = 33f * scale;
            float metaY = 56f * scale;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            string displayTitle = Group.HasMultipleVariants ? Group.DisplayName : Entry.DisplayName;
            string sourceText = CompactSourceLabel(Entry.Repository);

            using (Font nameFont = MakeFont(10.0f, FontStyle.Bold, scale))
            using (Font nameHoverFont = MakeFont(10.0f, FontStyle.Bold | FontStyle.Underline, scale))
            using (Font descFont = MakeFont(7.7f, FontStyle.Regular, scale))
            using (Font metaFont = MakeFont(7.4f, FontStyle.Regular, scale))
            using (Font sourceFont = MakeFont(7.3f, hoverSource ? FontStyle.Underline : FontStyle.Regular, scale))
            using (Font badgeFont = MakeFont(7.0f, FontStyle.Bold, scale))
            using (Font rightFont = MakeFont(7.4f, FontStyle.Regular, scale))
            using (var nameBrush = new SolidBrush(hoverTitle ? DashboardPalette.Accent : DashboardPalette.Ink))
            using (var descBrush = new SolidBrush(DashboardPalette.Muted))
            using (var sizeBrush = new SolidBrush(DashboardPalette.Text))
            using (var sourceBrush = new SolidBrush(hoverSource
                ? DashboardPalette.Accent
                : DashboardPalette.Mix(DashboardPalette.Accent, DashboardPalette.Muted, 0.72f)))
            using (var statusBrush = new SolidBrush(UiTheme.Ink(statusColor)))
            using (var rightFormat = new StringFormat(StringFormatFlags.NoWrap))
            using (var leftFormat = new StringFormat(StringFormatFlags.NoWrap))
            {
                rightFormat.Alignment = StringAlignment.Far;
                rightFormat.LineAlignment = StringAlignment.Near;
                rightFormat.Trimming = StringTrimming.EllipsisCharacter;
                leftFormat.Alignment = StringAlignment.Near;
                leftFormat.LineAlignment = StringAlignment.Near;
                leftFormat.Trimming = StringTrimming.EllipsisCharacter;

                // Right side of Row 1: optional fit badge pill + install/update status.
                float statusW = Math.Min((right - left) * 0.45f,
                    g.MeasureString(statusText ?? "", rightFont).Width + 2f * scale);
                float badgeW = 0f;
                float badgeH = 17f * scale;
                if (!string.IsNullOrWhiteSpace(fitBadgeText))
                {
                    badgeW = Math.Min(118f * scale,
                        g.MeasureString(fitBadgeText, badgeFont).Width + 12f * scale);
                }
                float rightReserved = statusW + (badgeW > 0 ? badgeW + 8f * scale : 0f) + 12f * scale;

                float titleMaxW = Math.Max(60f * scale, right - left - rightReserved);
                float measuredTitleW = Math.Min(titleMaxW,
                    g.MeasureString(displayTitle, nameFont).Width + 4f * scale);
                var nameRect = new RectangleF(left, titleY, titleMaxW, 22f * scale);
                g.DrawString(displayTitle, hoverTitle ? nameHoverFont : nameFont, nameBrush, nameRect, leftFormat);
                titleBounds = new RectangleF(left, titleY, Math.Max(40f * scale, measuredTitleW), 22f * scale);

                // Draw fit badge right to the left of status text.
                if (badgeW > 0)
                {
                    float bx = right - statusW - 8f * scale - badgeW;
                    float by = titleY + 2f * scale;
                    var badgeRect = new RectangleF(bx, by, badgeW, badgeH);
                    Color badgeInk = UiTheme.Ink(fitBadgeColor);
                    Color badgeBg = Color.FromArgb(UiTheme.IsLight ? 24 : 32, fitBadgeColor);
                    using (GraphicsPath bp = CardPanel.RoundRectF(badgeRect, 4f * scale))
                    using (var bg = new SolidBrush(badgeBg))
                    using (var fg = new SolidBrush(badgeInk))
                    using (var cf = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        cf.Alignment = StringAlignment.Center;
                        cf.LineAlignment = StringAlignment.Center;
                        cf.Trimming = StringTrimming.EllipsisCharacter;
                        g.FillPath(bg, bp);
                        g.DrawString(fitBadgeText, badgeFont, fg, badgeRect, cf);
                    }
                }

                var statusRect = new RectangleF(right - statusW - 4f * scale, titleY + 3f * scale,
                    statusW + 4f * scale, 18f * scale);
                g.DrawString(statusText ?? "", rightFont, statusBrush, statusRect, rightFormat);

                // Row 2: concise spec + context limit + short fit reason (truncated safely).
                float actionLeft = Action != null ? Action.Left : right - 136f * scale;
                float descMaxW = Math.Max(60f * scale, actionLeft - left - 12f * scale);
                string ctxText = Entry.ContextLimit > 0
                    ? UiLanguage.T(" · 上限 ", " · Max ") + ModelCatalog.FormatContext(Entry.ContextLimit)
                    : "";
                string descLine = Entry.EffectiveDescription + ctxText;
                if (!string.IsNullOrWhiteSpace(extraNoteText))
                {
                    descLine += " · " + extraNoteText;
                }
                else if (!string.IsNullOrWhiteSpace(fitReasonText))
                {
                    descLine += " · " + fitReasonText;
                }
                var descRect = new RectangleF(left, descY, descMaxW, 18f * scale);
                g.DrawString(descLine, descFont, descBrush, descRect, leftFormat);

                // Row 3: [Variant dropdown | static quant] + size + source link.
                float cursorX = showVariantSelector && VariantButton != null
                    ? VariantButton.Right + 10f * scale
                    : left;
                float row3MaxRight = actionLeft - 10f * scale;

                if (!showVariantSelector && !string.IsNullOrWhiteSpace(Entry.Quantization))
                {
                    string qText = Entry.Quantization;
                    float qw = g.MeasureString(qText, metaFont).Width + 4f * scale;
                    if (cursorX + qw < row3MaxRight)
                    {
                        g.DrawString(qText, metaFont, sizeBrush,
                            new RectangleF(cursorX, metaY, qw, 18f * scale), leftFormat);
                        cursorX += qw + 8f * scale;
                    }
                }

                string sizePart = Entry.SizeText;
                if (Entry.FileCount > 1)
                    sizePart += UiLanguage.T(" (" + Entry.FileCount + " 分片)", " (" + Entry.FileCount + " parts)");
                float sizeW = g.MeasureString(sizePart, metaFont).Width + 4f * scale;
                if (cursorX + sizeW < row3MaxRight)
                {
                    g.DrawString(sizePart, metaFont, sizeBrush,
                        new RectangleF(cursorX, metaY, sizeW, 18f * scale), leftFormat);
                    cursorX += sizeW + 10f * scale;
                }

                float sourceAvail = row3MaxRight - cursorX;
                if (sourceAvail > 48f * scale)
                {
                    float sourceW = Math.Min(sourceAvail,
                        g.MeasureString(sourceText, sourceFont).Width + 4f * scale);
                    var sourceRect = new RectangleF(cursorX, metaY, sourceW, 18f * scale);
                    g.DrawString(sourceText, sourceFont, sourceBrush, sourceRect, leftFormat);
                    sourceBounds = new RectangleF(cursorX, metaY - 1f * scale, Math.Max(1f, sourceW), 20f * scale);
                }
                else
                {
                    sourceBounds = RectangleF.Empty;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool nextSource = sourceBounds.Contains(e.Location);
            bool nextTitle = !nextSource && titleBounds.Contains(e.Location);
            Cursor nextCursor = (nextSource || nextTitle) ? Cursors.Hand : Cursors.Default;
            if (hoverSource != nextSource || hoverTitle != nextTitle || Cursor != nextCursor)
            {
                hoverSource = nextSource;
                hoverTitle = nextTitle;
                Cursor = nextCursor;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (sourceBounds.Contains(e.Location) && SourceClicked != null)
            {
                SourceClicked(this, EventArgs.Empty);
            }
            else if (titleBounds.Contains(e.Location) && DetailsClicked != null)
            {
                DetailsClicked(this, EventArgs.Empty);
            }
        }

        private static Font MakeFont(float points, FontStyle style, float scale)
        {
            return new Font("Microsoft YaHei UI", points * (96f / 72f) * scale, style,
                GraphicsUnit.Pixel);
        }
    }
}
