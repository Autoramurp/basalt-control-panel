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
    /// B3 dual/multi-GPU monitor embedded seamlessly inside the right half of
    /// resourcesCard (2 rows x 2 columns). Clicking or pressing Up/Down changes
    /// only the highlighted viewing card without touching GPU launch config.
    /// </summary>
    internal sealed class GpuMonitorTile : Control
    {
        private const int MaxHistory = 40;
        private readonly List<GpuReading> readings = new List<GpuReading>();
        private readonly Dictionary<string, List<double>> histories =
            new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, string> confirmedRoles = new Dictionary<int, string>();
        private int selectedGpuIndex = int.MinValue;
        private int pageOffset;
        private bool serviceRunning;

        internal event EventHandler SelectionChanged;

        internal int SelectedGpuIndex { get { return selectedGpuIndex; } }
        internal int CardCount { get { return readings.Count; } }

        internal bool ServiceRunning
        {
            get { return serviceRunning; }
            set
            {
                if (serviceRunning == value) return;
                serviceRunning = value;
                Invalidate();
            }
        }

        public GpuMonitorTile()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            TabStop = true;
            AccessibleRole = AccessibleRole.List;
            AccessibleName = UiLanguage.T("多卡监控", "Multi-GPU monitor");
        }

        /// <summary>
        /// Supplies confirmed primary/secondary role labels (from saved/resolved
        /// launch config). Cards without a confirmed entry display their GPU number.
        /// </summary>
        internal void SetConfirmedRoles(IList<int> orderedCardIndexes)
        {
            confirmedRoles.Clear();
            if (orderedCardIndexes != null)
            {
                for (int i = 0; i < orderedCardIndexes.Count; i++)
                {
                    int idx = orderedCardIndexes[i];
                    if (idx < 0 || confirmedRoles.ContainsKey(idx)) continue;
                    confirmedRoles[idx] = i == 0
                        ? UiLanguage.T("主卡", "Primary")
                        : (i == 1 ? UiLanguage.T("副卡", "Secondary")
                            : UiLanguage.T("副卡 " + i, "Peer " + i));
                }
            }
            Invalidate();
        }

        internal void SelectNextCard()
        {
            if (readings.Count == 0) return;
            int pos = ReadingsPosition(selectedGpuIndex);
            pos = (pos + 1) % readings.Count;
            selectedGpuIndex = readings[pos].Index;
            EnsureSelectedVisible();
            NotifySelectionChanged();
            Invalidate();
        }

        internal string PageSummary()
        {
            if (readings.Count <= 2) return "";
            int start = pageOffset + 1;
            int end = Math.Min(readings.Count, pageOffset + 2);
            return start + "–" + end + " / " + readings.Count;
        }

        internal static string HistoryKey(GpuReading gpu)
        {
            if (gpu == null) return "";
            if (!string.IsNullOrWhiteSpace(gpu.Uuid))
            {
                return "uuid:" + gpu.Uuid.Trim();
            }
            return "idx:" + gpu.Index.ToString(CultureInfo.InvariantCulture) +
                ":" + (gpu.PciBus ?? "").Trim();
        }

        internal List<double> HistorySnapshot(string key)
        {
            List<double> history;
            return histories.TryGetValue(key ?? "", out history) ? history : null;
        }

        private static void PushGpuHistory(List<double> history, double utilization)
        {
            if (history == null) return;
            bool valid = utilization >= 0 && !double.IsNaN(utilization) && !double.IsInfinity(utilization);
            if (valid)
            {
                history.Add(Math.Max(0, Math.Min(100, utilization)));
            }
            else
            {
                // Missing sensor reading is a gap, never zero. Collapse consecutive gaps.
                if (history.Count == 0 || double.IsNaN(history[history.Count - 1])) return;
                history.Add(double.NaN);
            }
            while (history.Count > MaxHistory)
            {
                history.RemoveAt(0);
            }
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

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GpuReading gpu in readings)
            {
                string key = HistoryKey(gpu);
                seen.Add(key);
                List<double> history;
                if (!histories.TryGetValue(key, out history))
                {
                    history = new List<double>();
                    histories[key] = history;
                }
                PushGpuHistory(history, gpu.Utilization);
            }
            var stale = new List<string>();
            foreach (string key in histories.Keys)
            {
                if (!seen.Contains(key))
                {
                    stale.Add(key);
                }
            }
            foreach (string key in stale)
            {
                histories.Remove(key);
            }

            if (readings.Count > 0 && !ContainsGpu(selectedGpuIndex))
            {
                selectedGpuIndex = readings[0].Index;
            }
            EnsureSelectedVisible();
            Invalidate();
        }

        public void Clear()
        {
            readings.Clear();
            histories.Clear();
            selectedGpuIndex = int.MinValue;
            pageOffset = 0;
            Invalidate();
        }

        private void EnsureSelectedVisible()
        {
            if (readings.Count <= 2)
            {
                pageOffset = 0;
                return;
            }
            int pos = ReadingsPosition(selectedGpuIndex);
            if (pos < pageOffset)
            {
                pageOffset = pos;
            }
            else if (pos >= pageOffset + 2)
            {
                pageOffset = pos - 1;
            }
            if (pageOffset > readings.Count - 2) pageOffset = readings.Count - 2;
            if (pageOffset < 0) pageOffset = 0;
        }

        private bool ContainsGpu(int index)
        {
            for (int i = 0; i < readings.Count; i++)
            {
                if (readings[i].Index == index) return true;
            }
            return false;
        }

        private int ReadingsPosition(int index)
        {
            for (int i = 0; i < readings.Count; i++)
            {
                if (readings[i].Index == index) return i;
            }
            return 0;
        }

        private void NotifySelectionChanged()
        {
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (readings.Count == 0) return;
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Right || e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                SelectNextCard();
                e.Handled = true;
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Left)
            {
                int pos = ReadingsPosition(selectedGpuIndex);
                pos = (pos - 1 + readings.Count) % readings.Count;
                selectedGpuIndex = readings[pos].Index;
                EnsureSelectedVisible();
                NotifySelectionChanged();
                Invalidate();
                e.Handled = true;
            }
        }

        private int HitRow(Point pt)
        {
            if (readings.Count == 0) return -1;
            int rowH = Math.Max(1, Height / 2);
            int row = pt.Y < rowH ? 0 : 1;
            int idx = pageOffset + row;
            return idx >= 0 && idx < readings.Count ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = HitRow(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && CanFocus) Focus();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                int hit = HitRow(e.Location);
                if (hit >= 0 && hit < readings.Count)
                {
                    if (selectedGpuIndex != readings[hit].Index)
                    {
                        selectedGpuIndex = readings[hit].Index;
                        NotifySelectionChanged();
                        Invalidate();
                    }
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = UiScale.For(this);
            int rule = Math.Max(1, (int)Math.Round(scale));
            int midX = Width / 2;
            int midY = Height / 2;

            // Hairlines aligned with resourcesCard 4x2 grid (lighter than the outer border).
            using (var lineBrush = new SolidBrush(DashboardPalette.InnerLine))
            {
                g.FillRectangle(lineBrush, 0, midY, Width, rule);
                int vInset = (int)Math.Round(Height * 0.09f);
                int r1H = Math.Max(1, midY - vInset * 2);
                int r2Y = midY + rule + vInset;
                int r2H = Math.Max(1, Height - midY - rule - vInset * 2);
                g.FillRectangle(lineBrush, midX, vInset, rule, r1H);
                g.FillRectangle(lineBrush, midX, r2Y, rule, r2H);
            }

            if (readings.Count == 0)
            {
                Font emptyF = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, scale);
                try
                {
                    TextRenderer.DrawText(g, UiLanguage.T("未检测到 NVIDIA 显卡", "No NVIDIA GPU detected"),
                        emptyF, ClientRectangle, DashboardPalette.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                finally { emptyF.Dispose(); }
                return;
            }

            int visibleCount = Math.Min(2, readings.Count - pageOffset);
            for (int row = 0; row < visibleCount; row++)
            {
                GpuReading gpu = readings[pageOffset + row];
                int rowTop = row == 0 ? 0 : midY + rule;
                int rowHeight = row == 0 ? midY : Height - midY - rule;

                Rectangle leftCell = new Rectangle(0, rowTop, midX, rowHeight);
                Rectangle rightCell = new Rectangle(midX + rule, rowTop, Width - midX - rule, rowHeight);

                string rolePrefix = ResolveRolePrefix(gpu);
                string shortModel = ShortGpuTitle(gpu.Name);
                string gpuLabel = string.IsNullOrEmpty(shortModel)
                    ? rolePrefix
                    : rolePrefix + " · " + shortModel;
                string vramLabel = UiLanguage.T(rolePrefix + "显存", rolePrefix + " VRAM");

                DrawGpuCell(g, leftCell, gpu, gpuLabel, scale);
                DrawVramCell(g, rightCell, gpu, vramLabel, scale);
            }
        }

        private string ResolveRolePrefix(GpuReading gpu)
        {
            string role;
            if (confirmedRoles.TryGetValue(gpu.Index, out role) && !string.IsNullOrEmpty(role))
            {
                return role;
            }
            return "GPU " + GpuInfo.DisplayNumber(gpu).ToString(CultureInfo.InvariantCulture);
        }

        private static string ShortGpuTitle(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string s = GpuInfo.ShortName(name);
            s = s.Replace("RTX ", "").Replace("GTX ", "").Trim();
            return s;
        }

        private void DrawGpuCell(Graphics g, Rectangle cell, GpuReading gpu, string label, float scale)
        {
            int padX = (int)Math.Round(13f * scale);
            int labelY = cell.Top + (int)Math.Round(7f * scale);
            int labelH = Math.Max(14, (int)Math.Round(15f * scale));
            float iconSize = 14f * scale;

            Color iconColor = DashboardPalette.Mix(DashboardPalette.Muted, DashboardPalette.CardBack, 0.88f);
            B3Icons.Draw(g, B3Icon.Gpu, new RectangleF(cell.Left + padX, labelY + (labelH - iconSize) / 2f, iconSize, iconSize), iconColor);

            Font labelF = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, scale);
            Font valF = B3Fonts.ScaledNumericPx(17f, FontStyle.Bold, scale);
            Font subF = B3Fonts.ScaledNumericPx(12f, FontStyle.Regular, scale);
            try
            {
                int textX = cell.Left + padX + (int)Math.Round(iconSize + 6f * scale);
                TextRenderer.DrawText(g, label, labelF,
                    new Rectangle(textX, labelY, Math.Max(1, cell.Right - padX - textX), labelH),
                    DashboardPalette.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                string mainText;
                string subText;
                if (gpu.Utilization >= 0)
                {
                    string pct = Math.Round(gpu.Utilization).ToString("0", CultureInfo.InvariantCulture);
                    string tempPart = gpu.Temperature >= 0
                        ? " · " + Math.Round(gpu.Temperature).ToString("0", CultureInfo.InvariantCulture) + "°C"
                        : "";
                    string powerPart = gpu.Power >= 0
                        ? " · " + Math.Round(gpu.Power).ToString("0", CultureInfo.InvariantCulture) + " W"
                        : "";
                    if (serviceRunning)
                    {
                        mainText = pct + "%";
                        subText = tempPart + powerPart;
                    }
                    else
                    {
                        mainText = pct;
                        subText = "%" + tempPart + powerPart;
                    }
                }
                else
                {
                    mainText = "—";
                    subText = "";
                }

                int valY = cell.Top + (int)Math.Round(24f * scale);
                int valH = Math.Max(18, (int)Math.Round(21f * scale));
                int maxW = Math.Max(10, cell.Width - padX * 2);
                DrawPairValue(g, new Rectangle(cell.Left + padX, valY, maxW, valH),
                    mainText, subText, valF, subF);

                List<double> history;
                histories.TryGetValue(HistoryKey(gpu), out history);
                int gaugeW = Math.Max(8, cell.Width - padX * 2);
                int gaugeX = cell.Left + padX;
                // B3-III: utilization is always a real trend curve. There is no
                // capsule-bar fallback when samples are missing or the service stops.
                int chartBottom = cell.Bottom - (int)Math.Round(6f * scale);
                int chartTop = valY + valH + (int)Math.Round(2f * scale);
                int chartH = Math.Min((int)Math.Round(20f * scale), chartBottom - chartTop);
                if (chartH >= Math.Max(6, (int)Math.Round(8f * scale)))
                {
                    B3Trend.Draw(g, history, MaxHistory,
                        new RectangleF(gaugeX, chartBottom - chartH, gaugeW, chartH),
                        100.0, DashboardPalette.ResourceTrend, scale);
                }
            }
            finally
            {
                labelF.Dispose();
                valF.Dispose();
                subF.Dispose();
            }
        }

        private void DrawVramCell(Graphics g, Rectangle cell, GpuReading gpu, string label, float scale)
        {
            int padX = (int)Math.Round(13f * scale);
            int labelY = cell.Top + (int)Math.Round(7f * scale);
            int labelH = Math.Max(14, (int)Math.Round(15f * scale));
            float iconSize = 14f * scale;

            Color iconColor = DashboardPalette.Mix(DashboardPalette.Muted, DashboardPalette.CardBack, 0.88f);
            B3Icons.Draw(g, B3Icon.Layers, new RectangleF(cell.Left + padX, labelY + (labelH - iconSize) / 2f, iconSize, iconSize), iconColor);

            Font labelF = B3Fonts.ScaledTextPx(12f, FontStyle.Regular, scale);
            Font valF = B3Fonts.ScaledNumericPx(17f, FontStyle.Bold, scale);
            Font subF = B3Fonts.ScaledNumericPx(12f, FontStyle.Regular, scale);
            try
            {
                int textX = cell.Left + padX + (int)Math.Round(iconSize + 6f * scale);
                TextRenderer.DrawText(g, label, labelF,
                    new Rectangle(textX, labelY, Math.Max(1, cell.Right - padX - textX), labelH),
                    DashboardPalette.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                string mainText = "—";
                string subText = "";
                float ratio = 0f;
                if (gpu.MemoryTotalMib > 0 && gpu.MemoryUsedMib >= 0)
                {
                    mainText = (gpu.MemoryUsedMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
                    subText = " / " + (gpu.MemoryTotalMib / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " GB";
                    ratio = (float)Math.Max(0.0, Math.Min(1.0, gpu.MemoryUsedMib / gpu.MemoryTotalMib));
                }

                int valY = cell.Top + (int)Math.Round(24f * scale);
                int valH = Math.Max(18, (int)Math.Round(21f * scale));
                int maxW = Math.Max(10, cell.Width - padX * 2);
                DrawPairValue(g, new Rectangle(cell.Left + padX, valY, maxW, valH),
                    mainText, subText, valF, subF);

                int barW = Math.Max(8, cell.Width - padX * 2);
                int barH = Math.Max(3, (int)Math.Round(3f * scale));
                int barX = cell.Left + padX;
                int barY = cell.Bottom - barH - (int)Math.Round(11f * scale);
                using (GraphicsPath tp = CardPanel.RoundRectF(new RectangleF(barX, barY, barW, barH), barH / 2f))
                using (var tf = new SolidBrush(DashboardPalette.Track))
                {
                    g.FillPath(tf, tp);
                }
                if (ratio > 0.002f)
                {
                    float fillW = Math.Max(barH, barW * ratio);
                    if (fillW > barW) fillW = barW;
                    using (GraphicsPath fp = CardPanel.RoundRectF(new RectangleF(barX, barY, fillW, barH), barH / 2f))
                    using (var ff = new SolidBrush(DashboardPalette.Accent))
                    {
                        g.FillPath(ff, fp);
                    }
                }
            }
            finally
            {
                labelF.Dispose();
                valF.Dispose();
                subF.Dispose();
            }
        }

        private static void DrawPairValue(Graphics g, Rectangle rect, string mainText, string subText,
            Font mainFont, Font subFont)
        {
            TextFormatFlags mf = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            Size mainSz = TextRenderer.MeasureText(g, mainText, mainFont, new Size(1000, rect.Height), mf);
            Size subSz = string.IsNullOrEmpty(subText)
                ? Size.Empty
                : TextRenderer.MeasureText(g, subText, subFont, new Size(1000, rect.Height), mf);
            int total = mainSz.Width + subSz.Width;
            Font useMain = mainFont;
            Font useSub = subFont;
            bool disposeFonts = false;
            try
            {
                if (total > rect.Width && total > 0)
                {
                    float fit = Math.Max(0.76f, rect.Width / (float)total);
                    useMain = new Font(mainFont.FontFamily, mainFont.Size * fit, mainFont.Style, mainFont.Unit);
                    useSub = new Font(subFont.FontFamily, subFont.Size * fit, subFont.Style, subFont.Unit);
                    disposeFonts = true;
                    mainSz = TextRenderer.MeasureText(g, mainText, useMain, new Size(1000, rect.Height), mf);
                }
                TextRenderer.DrawText(g, mainText, useMain, rect, DashboardPalette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                if (!string.IsNullOrEmpty(subText))
                {
                    int subX = rect.Left + mainSz.Width;
                    int subW = Math.Max(1, rect.Right - subX);
                    Rectangle subRect = new Rectangle(subX, rect.Top, subW, Math.Max(1, rect.Height - 1));
                    TextRenderer.DrawText(g, subText, useSub, subRect, DashboardPalette.Muted,
                        TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
            finally
            {
                if (disposeFonts)
                {
                    useMain.Dispose();
                    useSub.Dispose();
                }
            }
        }

        }
}
