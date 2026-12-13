using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A model row is drawn as one surface. Using child labels here caused
    /// opaque rectangles over the rounded card at high DPI, so all row text is
    /// painted directly on the card instead.
    /// </summary>
    internal sealed class ModelLibraryRow : CardPanel
    {
        internal readonly ModelCatalogEntry Entry;
        internal readonly FlatButton Action;
        internal event EventHandler SourceClicked;
        internal event EventHandler NotesClicked;
        private RectangleF notesBounds;
        private readonly Color restFill = Color.FromArgb(21, 28, 36);
        private readonly Color restBorder = Color.FromArgb(40, 51, 63);
        private float hoverT;

        private string statusText = "";
        private Color statusColor = Color.FromArgb(142, 156, 171);
        private RectangleF sourceBounds;
        private long contextLimit;

        internal ModelLibraryRow(ModelCatalogEntry entry)
        {
            Entry = entry;
            contextLimit = entry.ContextLimit;
            Size = new Size(650, 74);
            BackColor = restFill;
            FillColor = restFill;
            BorderColor = restBorder;
            Radius = 14;

            Action = new FlatButton();
            Action.Text = UiLanguage.T("下载", "Download");
            Action.Location = new Point(494, 44);
            Action.Size = new Size(138, 27);
            Action.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Action.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            Action.NormalBack = Color.FromArgb(29, 37, 46);
            Action.HoverBack = Color.FromArgb(42, 53, 65);
            Action.PressedBack = Color.FromArgb(23, 30, 38);
            Action.BorderColor = Color.FromArgb(44, 55, 68);
            Action.ForeColor = Color.FromArgb(190, 200, 211);
            Action.BackColor = Color.Transparent;
            Action.Cursor = Cursors.Hand;
            Controls.Add(Action);

            Action.MouseEnter += delegate { SetHover(true); };
            Action.MouseLeave += delegate { ReleaseHoverIfOutside(); };
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            SetHover(true);
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Cursor = Cursors.Default;
            ReleaseHoverIfOutside();
            base.OnMouseLeave(e);
        }

        private void ReleaseHoverIfOutside()
        {
            if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
            {
                SetHover(false);
            }
        }

        private void SetHover(bool over)
        {
            UiMotion.Animate(this, "row-hover", hoverT, over ? 1f : 0f,
                over ? 140 : 190, delegate(float amount)
                {
                    hoverT = amount;
                    FillColor = UiMotion.Blend(restFill, Color.FromArgb(27, 35, 45), amount);
                    BorderColor = UiMotion.Blend(restBorder, Color.FromArgb(58, 71, 86), amount);
                    Invalidate();
                });
        }

        internal void SetStatus(string text, Color color)
        {
            statusText = text ?? "";
            statusColor = color;
            Invalidate();
        }

        internal void SetContextLimit(long tokens)
        {
            if (contextLimit == tokens)
            {
                return;
            }
            contextLimit = tokens;
            Invalidate();
        }

        /// <summary>
        /// The second-line note. Legacy catalog text such as "1M context" is
        /// removed even when the current local file has no verified limit:
        /// otherwise a revised or repaired package would keep advertising the
        /// pinned package's old number.
        /// </summary>
        internal static string ContextNote(string fitNote, long contextLimit)
        {
            fitNote = fitNote ?? "";
            if (fitNote.IndexOf(" context", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var parts = new List<string>(fitNote.Split(
                    new[] { " · " }, StringSplitOptions.None));
                parts.RemoveAll(delegate(string part)
                {
                    return part.Trim().EndsWith(" context",
                        StringComparison.OrdinalIgnoreCase);
                });
                fitNote = string.Join(" · ", parts.ToArray());
            }
            if (contextLimit > 0)
            {
                string limit = ModelCatalog.FormatContext(contextLimit);
                if (!string.IsNullOrWhiteSpace(limit))
                {
                    string label = UiLanguage.T("最大上下文 " + limit,
                        "Max context " + limit);
                    fitNote = fitNote.Length == 0 ? label : label + " · " + fitNote;
                }
            }
            return fitNote;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            float scale = Math.Max(1f, UiScale.For(this));
            float left = 16f * scale;
            float right = Width - 16f * scale;
            float nameY = 5f * scale;
            float descY = 29f * scale;
            float sourceY = 52f * scale;

            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (Font nameFont = MakeFont(10.2f, FontStyle.Bold, scale))
            using (Font descFont = MakeFont(7.8f, FontStyle.Regular, scale))
            using (Font sourceFont = MakeFont(7.4f, FontStyle.Regular, scale))
            using (Font updateFont = MakeFont(7.2f, FontStyle.Regular, scale))
            using (Font rightFont = MakeFont(7.5f, FontStyle.Regular, scale))
            using (var nameBrush = new SolidBrush(UiTheme.Ink(Color.FromArgb(245, 248, 251))))
            using (var descBrush = new SolidBrush(UiTheme.Ink(Color.FromArgb(142, 156, 171))))
            using (var sourceBrush = new SolidBrush(UiTheme.Ink(Color.FromArgb(218, 177, 110))))
            using (var updateBrush = new SolidBrush(UiTheme.Ink(Color.FromArgb(132, 147, 162))))
            using (var statusBrush = new SolidBrush(UiTheme.Ink(statusColor)))
            using (var noteBrush = new SolidBrush(UiTheme.Ink(Color.FromArgb(122, 137, 152))))
            using (var rightFormat = new StringFormat(StringFormatFlags.NoWrap))
            using (var leftFormat = new StringFormat(StringFormatFlags.NoWrap))
            {
                rightFormat.Alignment = StringAlignment.Far;
                rightFormat.LineAlignment = StringAlignment.Near;
                rightFormat.Trimming = StringTrimming.EllipsisCharacter;
                leftFormat.Alignment = StringAlignment.Near;
                leftFormat.LineAlignment = StringAlignment.Near;
                leftFormat.Trimming = StringTrimming.EllipsisCharacter;

                e.Graphics.DrawString(Entry.DisplayName, nameFont, nameBrush, left, nameY);
                e.Graphics.DrawString(Entry.Description, descFont, descBrush, left, descY);
                string sourceText = UiLanguage.T("来源 · Hugging Face · ",
                    "Source · Hugging Face · ") + Entry.Repository;
                string publishedText = string.IsNullOrWhiteSpace(Entry.PublishedAt)
                    ? null
                    : UiLanguage.T("开源 ", "Open ") + "· " + Entry.PublishedAt;
                float textRight = Math.Max(left + 80f * scale, Action.Left - 12f * scale);
                float publishedWidth = string.IsNullOrWhiteSpace(publishedText)
                    ? 0f
                    : e.Graphics.MeasureString(publishedText, updateFont).Width;
                float sourceWidth = Math.Max(80f * scale,
                    textRight - left - (publishedWidth > 0f ? publishedWidth + 16f * scale : 0f));

                e.Graphics.DrawString(sourceText, sourceFont, sourceBrush,
                    new RectangleF(left, sourceY, sourceWidth, 22f * scale), leftFormat);

                if (publishedWidth > 0f)
                {
                    e.Graphics.DrawString(publishedText, updateFont, updateBrush,
                        new RectangleF(textRight - publishedWidth, sourceY, publishedWidth, 22f * scale),
                        rightFormat);
                }

                var rightRect = new RectangleF(left + 250f * scale, 4f * scale,
                    Math.Max(0f, right - left - 250f * scale), 22f * scale);
                float statusWidth = Math.Min(rightRect.Width, e.Graphics.MeasureString(statusText, rightFont).Width);
                notesBounds = new RectangleF(right - statusWidth, rightRect.Top, statusWidth, rightRect.Height);
                e.Graphics.DrawString(statusText, rightFont, statusBrush, rightRect, rightFormat);

                var noteRect = new RectangleF(left + 250f * scale, 27f * scale,
                    Math.Max(0f, right - left - 250f * scale), 20f * scale);
                string fitNote = ContextNote(Entry.FitNote, contextLimit);
                e.Graphics.DrawString(fitNote, rightFont, noteBrush, noteRect, rightFormat);

                sourceBounds = new RectangleF(left, sourceY - 2f * scale,
                    Math.Max(1f, sourceWidth), 22f * scale);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = sourceBounds.Contains(e.Location) || notesBounds.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && notesBounds.Contains(e.Location) && NotesClicked != null)
                NotesClicked(this, EventArgs.Empty);
            if (e.Button == MouseButtons.Left && sourceBounds.Contains(e.Location) &&
                SourceClicked != null)
            {
                SourceClicked(this, EventArgs.Empty);
            }
        }

        private static Font MakeFont(float points, FontStyle style, float scale)
        {
            return new Font("Microsoft YaHei UI", points * (96f / 72f) * scale, style,
                GraphicsUnit.Pixel);
        }
    }
}

