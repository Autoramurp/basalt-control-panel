using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// One monitor card for the local NVIDIA cards. The card shows one card at
    /// a time; when a second card is present, its GPU number is a clickable tab
    /// and switching tabs switches the graph and readout together.
    /// </summary>
    internal sealed class GpuMonitorTile : Control
    {
        private const int MaxHistory = 40;
        private static readonly Color Accent = Color.FromArgb(240, 166, 58);
        private static readonly Color Second = Color.FromArgb(92, 174, 255);

        private readonly Font captionFont;
        private readonly Font tabFont;
        private readonly Font labelFont;
        private readonly Font valueFont;
        private readonly Font detailFont;
        private readonly List<GpuReading> readings = new List<GpuReading>();
        private readonly Dictionary<int, List<double>> histories =
            new Dictionary<int, List<double>>();
        private int selectedGpuIndex = int.MinValue;

        public GpuMonitorTile()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            captionFont = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            tabFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Bold, GraphicsUnit.Point);
            labelFont = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
            valueFont = new Font("Microsoft YaHei UI", 10.2F, FontStyle.Bold, GraphicsUnit.Point);
            detailFont = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
        }

        public void UpdateReadings(IList<GpuReading> values)
        {
            readings.Clear();
            if (values != null)
            {
                foreach (GpuReading gpu in values)
                {
                    if (gpu != null && gpu.Index >= 0)
                    {
                        readings.Add(gpu);
                    }
                }
            }
            readings.Sort(delegate(GpuReading a, GpuReading b)
            {
                int result = GpuInfo.DisplayNumber(a).CompareTo(GpuInfo.DisplayNumber(b));
                return result != 0 ? result : a.Index.CompareTo(b.Index);
            });

            var seen = new HashSet<int>();
            foreach (GpuReading gpu in readings)
            {
                seen.Add(gpu.Index);
                List<double> history;
                if (!histories.TryGetValue(gpu.Index, out history))
                {
                    history = new List<double>();
                    histories[gpu.Index] = history;
                }
                if (gpu.Utilization >= 0)
                {
                    history.Add(Math.Max(0, gpu.Utilization));
                    if (history.Count > MaxHistory)
                    {
                        history.RemoveAt(0);
                    }
                }
            }
            var stale = new List<int>();
            foreach (int index in histories.Keys)
            {
                if (!seen.Contains(index))
                {
                    stale.Add(index);
                }
            }
            foreach (int index in stale)
            {
                histories.Remove(index);
            }

            if (readings.Count > 0 && !ContainsGpu(selectedGpuIndex))
            {
                selectedGpuIndex = readings[0].Index;
            }
            Invalidate();
        }

        public void Clear()
        {
            readings.Clear();
            histories.Clear();
            selectedGpuIndex = int.MinValue;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = S(10);
            Color gpuTop = UiTheme.IsLight ? UiTheme.CardTopBack : Color.FromArgb(24, 31, 41);
            Color gpuBottom = UiTheme.IsLight ? UiTheme.CardBottomBack : Color.FromArgb(18, 24, 33);
            Color gpuBorder = UiTheme.IsLight ? Color.FromArgb(212, 220, 230) : Color.FromArgb(46, 57, 71);
            using (GraphicsPath path = CardPanel.RoundRect(rect, radius))
            using (Brush fill = new LinearGradientBrush(rect, gpuTop, gpuBottom, 90f))
            using (var border = new Pen(gpuBorder, Math.Max(1f, UiScale.For(this) * 0.7f)))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }

            int pad = S(12);
            TextRenderer.DrawText(e.Graphics, UiLanguage.T("GPU 监控", "GPU MONITOR"),
                UiScale.FontFor(this, captionFont),
                new Rectangle(pad, S(6), S(92), S(16)),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            if (readings.Count == 0)
            {
                TextRenderer.DrawText(e.Graphics, UiLanguage.T("未检测到 NVIDIA 显卡", "No NVIDIA GPU detected"),
                    UiScale.FontFor(this, detailFont),
                    new Rectangle(pad, S(26), Width - pad * 2, Math.Max(1, Height - S(34))),
                    UiTheme.TextFaint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            DrawTabs(e.Graphics);
            GpuReading gpu = SelectedGpu();
            if (gpu == null)
            {
                return;
            }
            DrawReadout(e.Graphics, gpu);
        }

        private void DrawTabs(Graphics g)
        {
            List<Rectangle> tabs = TabBounds();
            for (int i = 0; i < tabs.Count; i++)
            {
                GpuReading gpu = readings[i];
                bool selected = gpu.Index == selectedGpuIndex;
                Rectangle tab = tabs[i];
                Color color = UiTheme.Ink(GpuColor(i));
                if (selected)
                {
                    using (GraphicsPath path = CardPanel.RoundRect(tab, S(4)))
                    using (var fill = new SolidBrush(Color.FromArgb(38, color)))
                    using (var border = new Pen(Color.FromArgb(95, color), Math.Max(1f, UiScale.For(this) * 0.6f)))
                    {
                        g.FillPath(fill, path);
                        g.DrawPath(border, path);
                    }
                }
                TextRenderer.DrawText(g, "GPU " + GpuInfo.DisplayNumber(gpu).ToString(CultureInfo.InvariantCulture),
                    UiScale.FontFor(this, tabFont), tab,
                    selected ? color : UiTheme.Ink(Color.FromArgb(112, 127, 142)),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            }
        }

        private void DrawReadout(Graphics g, GpuReading gpu)
        {
            int pad = S(12);
            int top = S(28);
            int bottom = Height - S(7);
            int gap = S(5);
            int gridWidth = Math.Max(1, Width - pad * 2);
            int tileWidth = Math.Max(1, (gridWidth - gap) / 2);
            int chartHeight = Math.Min(S(25), Math.Max(S(18), (bottom - top) / 4));
            int gridBottom = bottom - chartHeight - S(4);
            int tileHeight = Math.Max(1, (gridBottom - top - gap) / 2);

            // Four separate metric cards in a 2x2 grid. The original four-card
            // dashboard put each number on its own card; this keeps that
            // readable card form inside the one GPU monitor card instead of
            // squeezing four values into a single row.
            DrawMetricTile(g, new Rectangle(pad, top, tileWidth, tileHeight),
                UiLanguage.T("温度", "TEMP"), FormatNumber(gpu.Temperature, "°C"));
            DrawMetricTile(g, new Rectangle(pad + tileWidth + gap, top, tileWidth, tileHeight),
                UiLanguage.T("占用", "UTIL"), FormatNumber(gpu.Utilization, "%"));
            DrawMetricTile(g, new Rectangle(pad, top + tileHeight + gap, tileWidth, tileHeight),
                UiLanguage.T("显存", "VRAM"), FormatMemory(gpu));
            DrawMetricTile(g, new Rectangle(pad + tileWidth + gap, top + tileHeight + gap,
                    tileWidth, tileHeight),
                UiLanguage.T("功耗", "POWER"), FormatNumber(gpu.Power, "W"));

            Rectangle chart = new Rectangle(pad, gridBottom + S(4), gridWidth, chartHeight);
            int labelHeight = Math.Min(S(12), Math.Max(S(8), chart.Height / 2));
            TextRenderer.DrawText(g, UiLanguage.T("利用率", "UTILIZATION"),
                UiScale.FontFor(this, labelFont),
                new Rectangle(chart.Left, chart.Top, chart.Width / 2, labelHeight),
                UiTheme.Ink(Color.FromArgb(104, 119, 134)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, GpuInfo.ShortName(gpu.Name),
                UiScale.FontFor(this, detailFont),
                new Rectangle(chart.Left + chart.Width / 2, chart.Top, chart.Width / 2, labelHeight),
                UiTheme.Ink(Color.FromArgb(103, 117, 132)),
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            chart = new Rectangle(chart.Left, chart.Top + labelHeight, chart.Width,
                Math.Max(1, chart.Height - labelHeight));
            List<double> history;
            histories.TryGetValue(gpu.Index, out history);
            DrawSparkline(g, history, chart, UiTheme.Ink(GpuColor(ReadingsPosition(gpu.Index))));
        }

        private void DrawMetricTile(Graphics g, Rectangle area, string label, string value)
        {
            int radius = S(7);
            using (GraphicsPath path = CardPanel.RoundRect(area, radius))
            using (var fill = new SolidBrush(UiTheme.Surface(Color.FromArgb(25, 33, 42))))
            using (var border = new Pen(UiTheme.Border(Color.FromArgb(40, 51, 63)),
                       Math.Max(1f, UiScale.For(this) * 0.6f)))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            int textLeft = area.Left + S(7);
            int textWidth = Math.Max(1, area.Width - S(14));
            TextRenderer.DrawText(g, label, UiScale.FontFor(this, labelFont),
                new Rectangle(textLeft, area.Top + S(2), textWidth, S(12)),
                UiTheme.Ink(Color.FromArgb(111, 126, 141)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, value, UiScale.FontFor(this, valueFont),
                new Rectangle(textLeft, area.Top + S(13), textWidth,
                    Math.Max(1, area.Height - S(13))),
                UiTheme.Ink(Color.FromArgb(221, 230, 239)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static string FormatNumber(double value, string suffix)
        {
            return value >= 0
                ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + suffix
                : "—";
        }

        private static string FormatMemory(GpuReading gpu)
        {
            return gpu.MemoryTotalMib > 0
                ? GpuInfo.FormatGiB(gpu.MemoryUsedMib) + "/" + GpuInfo.FormatGiB(gpu.MemoryTotalMib)
                : "—";
        }

        private GpuReading SelectedGpu()
        {
            foreach (GpuReading gpu in readings)
            {
                if (gpu.Index == selectedGpuIndex)
                {
                    return gpu;
                }
            }
            return readings.Count > 0 ? readings[0] : null;
        }

        private bool ContainsGpu(int index)
        {
            foreach (GpuReading gpu in readings)
            {
                if (gpu.Index == index)
                {
                    return true;
                }
            }
            return false;
        }

        private int ReadingsPosition(int index)
        {
            for (int i = 0; i < readings.Count; i++)
            {
                if (readings[i].Index == index)
                {
                    return i;
                }
            }
            return 0;
        }

        private Color GpuColor(int position)
        {
            return position == 0 ? Accent : Second;
        }

        private List<Rectangle> TabBounds()
        {
            var result = new List<Rectangle>();
            int pad = S(10);
            int right = Width - S(12);
            int top = S(6);
            int height = S(16);
            for (int i = readings.Count - 1; i >= 0; i--)
            {
                string text = "GPU " + GpuInfo.DisplayNumber(readings[i]).ToString(CultureInfo.InvariantCulture);
                Size size = TextRenderer.MeasureText(text, UiScale.FontFor(this, tabFont));
                int width = Math.Min(S(64), Math.Max(S(40), size.Width + S(10)));
                Rectangle tab = new Rectangle(right - width, top, width, height);
                result.Insert(0, tab);
                right = tab.Left - S(4);
                if (right < pad)
                {
                    break;
                }
            }
            return result;
        }

        private int HitTab(Point point)
        {
            List<Rectangle> tabs = TabBounds();
            for (int i = 0; i < tabs.Count && i < readings.Count; i++)
            {
                if (tabs[i].Contains(point))
                {
                    return i;
                }
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = HitTab(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int hit = HitTab(e.Location);
            if (hit >= 0 && hit < readings.Count)
            {
                selectedGpuIndex = readings[hit].Index;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        private void DrawSparkline(Graphics g, List<double> source, Rectangle rect, Color color)
        {
            if (rect.Width <= 2 || rect.Height <= 2)
            {
                return;
            }
            using (var grid = new Pen(UiTheme.IsLight
                ? Color.FromArgb(28, 30, 48, 68)
                : Color.FromArgb(26, 255, 255, 255), 1f))
            {
                g.DrawLine(grid, rect.Left, rect.Top + rect.Height / 2f, rect.Right, rect.Top + rect.Height / 2f);
            }
            if (source == null || source.Count < 2)
            {
                return;
            }

            float step = rect.Width / (float)(source.Count - 1);
            var points = new PointF[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                double normalized = Math.Max(0, Math.Min(1, source[i] / 100.0));
                points[i] = new PointF(
                    rect.Left + i * step,
                    rect.Bottom - (float)(normalized * rect.Height));
            }

            using (var line = new GraphicsPath())
            {
                line.AddLines(points);
                using (var area = (GraphicsPath)line.Clone())
                {
                    area.AddLine(rect.Right, rect.Bottom, rect.Left, rect.Bottom);
                    area.CloseFigure();
                    using (var fill = new LinearGradientBrush(
                        rect,
                        Color.FromArgb(66, color),
                        Color.FromArgb(2, color),
                        90f))
                    {
                        g.FillPath(fill, area);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(220, color),
                           Math.Max(1f, UiScale.For(this) * 0.8f)))
                {
                    g.DrawPath(pen, line);
                }
                float dotRadius = Math.Max(1.5f, UiScale.For(this) * 1.1f);
                using (var dot = new SolidBrush(Color.FromArgb(246, color)))
                {
                    PointF last = points[points.Length - 1];
                    g.FillEllipse(dot, last.X - dotRadius, last.Y - dotRadius,
                        dotRadius * 2, dotRadius * 2);
                }
            }
        }

        private int S(int value)
        {
            return (int)Math.Round(value * UiScale.For(this));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                captionFont.Dispose();
                tabFont.Dispose();
                labelFont.Dispose();
                valueFont.Dispose();
                detailFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
