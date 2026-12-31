using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal enum NoticeRole { Title, Subtitle, Hardware, Cause, PromptCause, Advice, Normal, Muted, Success, Warning, Error, Section }

    internal sealed class NoticeLine
    {
        internal readonly string Text;
        internal readonly NoticeRole Role;

        internal NoticeLine(string text, NoticeRole role = NoticeRole.Normal)
        {
            Text = text;
            Role = role;
        }
    }

    internal sealed class NoticeText : Control
    {
        private readonly IList<NoticeLine> report;

        private sealed class Row
        {
            internal string Text;
            internal Font Font;
            internal NoticeRole Role;
            internal int Gap;
        }

        private readonly List<Row> lines = new List<Row>();
        private readonly List<Font> fonts = new List<Font>();
        private readonly DarkScrollBar bar = new DarkScrollBar();
        private int pageLines;
        private readonly string title, subtitle, hardware, cause;
        private readonly IList<string> advice;
        private int width;
        private const TextFormatFlags DrawFlags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;
        internal int LineCount { get { return lines.Count; } }
        internal int ContentHeight { get; private set; }
        internal int FirstLine { get { return bar.Value; } }

        internal NoticeText(string title, string subtitle, string hardware, string cause, IList<string> advice, IList<NoticeLine> report = null)
        {
            this.report = report;
            this.title = title;
            this.subtitle = subtitle;
            this.hardware = hardware;
            this.cause = cause;
            this.advice = advice;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            DoubleBuffered = true;
            TabStop = true;
            var summary = new List<string> { title, subtitle, hardware, cause };
            if (report != null) foreach (var line in report) summary.Add(line.Text);
            if (advice != null) summary.AddRange(advice);
            summary.RemoveAll(string.IsNullOrWhiteSpace);
            AccessibleName = string.Join(Environment.NewLine, summary);
            bar.LineMode = true;
            bar.BackColor = Color.Transparent;
            Controls.Add(bar);
            bar.ValueChanged += delegate { Invalidate(); };
        }

        private Font Face(float size, float scale, bool bold)
        {
            Font font = UiScale.CreateFont("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, scale);
            fonts.Add(font);
            return font;
        }

        internal void Reflow(float scale, bool prompt = false)
        {
            int old = bar.Value;
            bar.Value = 0;
            lines.Clear();
            ClearFonts();
            int gutter = (int)Math.Ceiling(12 * scale);
            bar.SetBounds(Width - gutter, 0, gutter, Height);
            width = Math.Max(1, Width - gutter - (int)Math.Ceiling(7 * scale));
            var normal = Face(9f, scale, false);
            using (Graphics measure = IsHandleCreated ? CreateGraphics() : null)
            {
                Add(title, Face(14f, scale, true), NoticeRole.Title, 0, measure);
                Add(subtitle, normal, report == null ? NoticeRole.Subtitle : NoticeRole.Muted, 1, measure);
                if (report != null)
                {
                    var heading = Face(9f, scale, true);
                    foreach (var line in report)
                    {
                        bool section = line.Role == NoticeRole.Section;
                        Add(line.Text, section ? heading : normal, line.Role,
                            section ? 8 : (line == report[0] ? 6 : 2), measure);
                    }
                }
                Add(hardware, Face(8f, scale, false), NoticeRole.Hardware, 0, measure);
                Add(cause, Face(9.6f, scale, false), prompt ? NoticeRole.PromptCause : NoticeRole.Cause, prompt ? 11 : 5, measure);
                if (advice != null)
                {
                    foreach (string tip in advice)
                        if (!string.IsNullOrWhiteSpace(tip)) Add("· " + tip, normal, NoticeRole.Advice, 3, measure);
                }
            }
            int contentHeight = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    contentHeight += lines[i].Gap;
                }
                contentHeight += lines[i].Font.Height;
            }
            ContentHeight = contentHeight;
            int start = lines.Count, used = 0;
            while (start > 0)
            {
                int next = used + lines[start - 1].Font.Height + (start < lines.Count ? lines[start].Gap : 0);
                if (next > Height) break;
                used = next;
                start--;
            }
            pageLines = Math.Max(1, lines.Count - start);
            bar.Configure(start, pageLines, old);
            Invalidate();
        }

        private void Add(string value, Font font, NoticeRole role, int gap, IDeviceContext dc)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            foreach (string paragraph in value.Replace("\r\n", "\n").Replace('\r','\n').Replace("\t","    ").Split('\n'))
            {
                // Break even a long path or an unspaced engine token. Do not split a surrogate pair.
                int[] offsets = StringInfo.ParseCombiningCharacters(paragraph);
                for (int first = 0; first < offsets.Length;)
                {
                    int low = first + 1, high = Math.Min(offsets.Length, first + 512);
                    while (low < high)
                    {
                        int mid = (low + high + 1) / 2;
                        int end = mid == offsets.Length ? paragraph.Length : offsets[mid];
                        string part = paragraph.Substring(offsets[first], end - offsets[first]);
                        int measured = dc != null
                            ? TextRenderer.MeasureText(dc, part, font, Size.Empty, DrawFlags).Width
                            : UiText.Measure(part, font, Size.Empty, DrawFlags).Width;
                        if (measured <= width) low = mid;
                        else high = mid - 1;
                    }
                    if (low < offsets.Length && char.IsLetterOrDigit(paragraph[offsets[low]]) &&
                        paragraph[offsets[low]] < 128)
                    {
                        for (int i = low - 1; i > first + (low - first) / 2; i--)
                            if (char.IsWhiteSpace(paragraph[offsets[i]])) { low = i + 1; break; }
                    }
                    int last = low == offsets.Length ? paragraph.Length : offsets[low];
                    lines.Add(new Row { Text = paragraph.Substring(offsets[first], last - offsets[first]),
                        Font = font, Role = role, Gap = (int)Math.Round(gap * font.Size / 12f) });
                    gap = 0;
                    first = low;
                }
            }
        }

        private static Color ColorForRole(NoticeRole role)
        {
            switch (role)
            {
                case NoticeRole.Success: return DashboardPalette.Green;
                case NoticeRole.Warning: return DashboardPalette.Warning;
                case NoticeRole.Error: return DashboardPalette.Red;
                case NoticeRole.Muted: return DashboardPalette.Muted;
                case NoticeRole.Section:
                case NoticeRole.Title: return DashboardPalette.Ink;
                case NoticeRole.Subtitle: return DashboardPalette.Warning;
                case NoticeRole.Hardware: return DashboardPalette.Muted;
                case NoticeRole.Cause: return DashboardPalette.Red;
                case NoticeRole.PromptCause: return DashboardPalette.Text;
                default: return DashboardPalette.Text;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int y = 0;
            for (int i = bar.Value; i < lines.Count; i++)
            {
                var row = lines[i];
                if (i > bar.Value) y += row.Gap;
                if (y + row.Font.Height > Height) break;
                TextRenderer.DrawText(e.Graphics, row.Text, row.Font, new Point(1, y),
                    ColorForRole(row.Role), DrawFlags);
                y += row.Font.Height;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { ScrollWheel(e.Delta); }
        internal void ScrollWheel(int delta) { if (delta != 0) MoveLines(-Math.Sign(delta) * 3); }
        private void MoveLines(int delta)
        {
            int last = bar.Maximum;
            bar.Value = Math.Max(0, Math.Min(last, bar.Value + delta));
        }

        internal bool Navigate(Keys key)
        {
            int page = Math.Max(1, pageLines - 2);
            switch (key)
            {
                case Keys.Down: MoveLines(1); break;
                case Keys.Up: MoveLines(-1); break;
                case Keys.PageDown: MoveLines(page); break;
                case Keys.PageUp: MoveLines(-page); break;
                case Keys.Home: MoveLines(-lines.Count); break;
                case Keys.End: MoveLines(lines.Count); break;
                default: return false;
            }
            return true;
        }

        private void ClearFonts()
        {
            foreach (var font in fonts) font.Dispose();
            fonts.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClearFonts();
            base.Dispose(disposing);
        }
    }
}
