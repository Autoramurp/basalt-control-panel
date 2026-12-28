using System;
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
        private RectangleF sourceBounds;

        private string statusText = "";
        private Color statusColor = Color.FromArgb(142, 156, 171);

        internal ModelLibraryRow(ModelCatalogEntry entry)
        {
            Entry = entry;
            B3Style = true;
            Size = new Size(650, 78);
            Radius = 8;

            Action = new FlatButton();
            Action.Text = UiLanguage.T("下载", "Download");
            Action.Location = new Point(494, 38);
            Action.Size = new Size(138, 28);
            Action.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Action.B3Variant = B3ButtonVariant.Secondary;
            Action.BackColor = Color.Transparent;
            Action.Cursor = Cursors.Hand;
            Controls.Add(Action);
            PositionAction();
        }

        private float LayoutScale()
        {
            float scale = UiScale.For(this);
            return scale > 0.05f ? scale : 1f;
        }

        internal int PreferredHeightForWidth(int width)
        {
            return (int)Math.Round(78f * LayoutScale());
        }

        private void PositionAction()
        {
            if (Action == null) return;
            float scale = LayoutScale();
            int actionW = (int)Math.Round(132f * scale);
            int actionH = (int)Math.Round(28f * scale);
            if (Action.Width != actionW || Action.Height != actionH)
                Action.Size = new Size(actionW, actionH);
            int rightMargin = (int)Math.Round(16f * scale);
            int y = (int)Math.Round(39f * scale);
            int x = Math.Max(0, Width - rightMargin - actionW);
            if (Action.Left != x || Action.Top != y)
                Action.Location = new Point(x, y);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PositionAction();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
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

            float scale = Math.Max(1f, UiScale.For(this));
            float left = 18f * scale;
            float right = Width - 16f * scale;
            float nameY = 9f * scale;
            float descY = 32f * scale;
            float sourceY = 52f * scale;

            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            bool hoverSource = Cursor == Cursors.Hand;
            string sourceText = CompactSourceLabel(Entry.Repository);
            using (Font nameFont = MakeFont(10.2f, FontStyle.Bold, scale))
            using (Font descFont = MakeFont(7.9f, FontStyle.Regular, scale))
            using (Font sourceFont = MakeFont(7.4f, hoverSource ? FontStyle.Underline : FontStyle.Regular, scale))
            using (Font rightFont = MakeFont(7.5f, FontStyle.Regular, scale))
            using (var nameBrush = new SolidBrush(DashboardPalette.Ink))
            using (var descBrush = new SolidBrush(DashboardPalette.Muted))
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

                float statusWidth = Math.Min(right - left,
                    e.Graphics.MeasureString(statusText ?? "", rightFont).Width);
                float nameMaxW = Math.Max(40f * scale,
                    right - left - Math.Max(84f * scale, statusWidth + 14f * scale));
                var nameRect = new RectangleF(left, nameY, nameMaxW, 23f * scale);
                e.Graphics.DrawString(Entry.DisplayName, nameFont, nameBrush, nameRect, leftFormat);

                var statusRect = new RectangleF(left, nameY + 2f * scale, right - left, 20f * scale);
                e.Graphics.DrawString(statusText ?? "", rightFont, statusBrush, statusRect, rightFormat);

                float actionLeft = Action != null ? Action.Left : right - 144f * scale;
                float textMaxW = Math.Max(40f * scale, actionLeft - left - 14f * scale);
                var descRect = new RectangleF(left, descY, textMaxW, 19f * scale);
                e.Graphics.DrawString(Entry.Description, descFont, descBrush, descRect, leftFormat);

                float sourceW = Math.Min(textMaxW,
                    e.Graphics.MeasureString(sourceText, sourceFont).Width + 4f * scale);
                var sourceRect = new RectangleF(left, sourceY, sourceW, 19f * scale);
                e.Graphics.DrawString(sourceText, sourceFont, sourceBrush, sourceRect, leftFormat);
                sourceBounds = new RectangleF(left, sourceY - 1f * scale, Math.Max(1f, sourceW), 20f * scale);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor next = sourceBounds.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            if (Cursor != next)
            {
                Cursor = next;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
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