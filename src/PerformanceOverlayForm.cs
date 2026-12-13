using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A small, always-on-top performance readout. The main window pushes the
    /// same metrics it already polls every second, so the overlay adds no extra
    /// HTTP traffic and stays in sync with the main card.
    /// </summary>
    internal sealed class PerformanceOverlaySnapshot
    {
        internal double DecodeTokS;
        internal bool DecodeLive;
        internal double PrefillTokS;
        internal bool PrefillLive;
        internal bool PrefillAvailable;
        internal double CpuPercent = -1;
        internal double GpuPercent = -1;
        internal double GpuTemp = -1;
        internal double GpuPower = -1;
        internal double GpuUsedMib;
        internal double GpuTotalMib;
        internal long ContextUsed;
        internal long ContextMax;
        internal bool ServiceRunning;
        internal bool Loaded;
        internal string ModelName = "";
    }

    internal enum PerformanceOverlayMode
    {
        All,
        Speed,
        Hardware,
        Compact
    }

    internal static class PerformanceOverlayPreference
    {
        private const string EnabledKey = "performance_overlay";
        private const string OpacityKey = "performance_overlay_opacity";
        private const string ModeKey = "performance_overlay_mode";

        internal static bool Enabled
        {
            get
            {
                return string.Equals(
                    LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, EnabledKey).Trim(),
                    "1", StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static int Opacity
        {
            get
            {
                int value;
                if (!int.TryParse(LauncherStorage.ReadValue(
                    LauncherStorage.PrefsReadPath, OpacityKey).Trim(), out value) ||
                    value <= 0)
                {
                    value = 90;
                }
                return Math.Max(40, Math.Min(100, value));
            }
        }

        internal static PerformanceOverlayMode Mode
        {
            get
            {
                string value = LauncherStorage.ReadValue(
                    LauncherStorage.PrefsReadPath, ModeKey).Trim();
                switch (value.ToLowerInvariant())
                {
                    case "speed": return PerformanceOverlayMode.Speed;
                    case "hardware": return PerformanceOverlayMode.Hardware;
                    case "compact": return PerformanceOverlayMode.Compact;
                    default: return PerformanceOverlayMode.All;
                }
            }
        }

        internal static string ModeKeyValue(PerformanceOverlayMode mode)
        {
            switch (mode)
            {
                case PerformanceOverlayMode.Speed: return "speed";
                case PerformanceOverlayMode.Hardware: return "hardware";
                case PerformanceOverlayMode.Compact: return "compact";
                default: return "all";
            }
        }

        internal static bool Save(bool enabled, int opacity, PerformanceOverlayMode mode)
        {
            var updates = new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>(
                    EnabledKey, enabled ? "1" : "0"),
                new System.Collections.Generic.KeyValuePair<string, string>(
                    OpacityKey, Math.Max(40, Math.Min(100, opacity)).ToString(
                        CultureInfo.InvariantCulture)),
                new System.Collections.Generic.KeyValuePair<string, string>(
                    ModeKey, ModeKeyValue(mode))
            };
            return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, updates);
        }
    }

    /// <summary>
    /// The overlay paints its whole face itself instead of using child labels.
    /// A per-monitor DPI-aware process and a DPI-virtualized process expose
    /// different client sizes for the same window; measuring the real device
    /// DPI once and scaling a single design surface keeps every line of text
    /// inside its own row at 100%, 150% and 200% scaling.
    /// </summary>
    internal sealed class PerformanceOverlayForm : Form
    {
        private static PerformanceOverlayForm current;
        private static Form anchorForm;

        private static readonly Font TitleFont =
            new Font("Microsoft YaHei UI", 15F, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font CaptionFont =
            new Font("Microsoft YaHei UI", 11F, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font SpeedFont =
            new Font("Microsoft YaHei UI", 38F, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font UnitFont =
            new Font("Microsoft YaHei UI", 11F, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font RowLabelFont =
            new Font("Microsoft YaHei UI", 11.5F, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font RowValueFont =
            new Font("Microsoft YaHei UI", 12F, FontStyle.Bold, GraphicsUnit.Pixel);

        private PerformanceOverlaySnapshot snapshot = new PerformanceOverlaySnapshot();
        private PerformanceOverlayMode mode;
        private int opacityPercent;
        private float scale = 1F;
        private bool userMoved;

        private PerformanceOverlayForm()
        {
            mode = PerformanceOverlayPreference.Mode;
            opacityPercent = PerformanceOverlayPreference.Opacity;

            Text = UiLanguage.T("Basalt 性能", "Basalt Perf");
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(DesignWidth, DesignHeight);
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            DoubleBuffered = true;
            Opacity = opacityPercent / 100.0;
            SetStyle(ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw, true);
        }

        private int DesignWidth
        {
            get
            {
                if (mode == PerformanceOverlayMode.Speed)
                {
                    return 144;
                }
                return mode == PerformanceOverlayMode.Compact ? 154 : 164;
            }
        }

        private int DesignHeight
        {
            get
            {
                switch (mode)
                {
                    case PerformanceOverlayMode.Speed: return 164;
                    case PerformanceOverlayMode.Hardware: return 184;
                    case PerformanceOverlayMode.Compact: return 174;
                    default: return 318;
                }
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: no Alt-Tab entry.
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDeviceScale();
        }

        protected override void OnShown(EventArgs e)
        {
            // A DPI-virtualized handle can grow by the non-client frame during
            // its first show; enforce the design surface once more before
            // placing it beside the console.
            ClientSize = new Size(
                (int)Math.Round(DesignWidth * scale),
                (int)Math.Round(DesignHeight * scale));
            PlaceBesideConsole();
            base.OnShown(e);
        }

        private void PlaceBesideConsole()
        {
            Form anchor = anchorForm;
            if (anchor == null || anchor.IsDisposed || !anchor.Visible)
            {
                Rectangle fallback = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(fallback.Right - Width - 24, fallback.Bottom - Height - 24);
                return;
            }

            Rectangle work = Screen.FromControl(anchor).WorkingArea;
            int gap = Math.Max(12, (int)Math.Round(16 * scale));
            int x = anchor.Left - Width - gap;
            int y = anchor.Top;
            if (x < work.Left + 12)
            {
                x = anchor.Right + gap;
            }
            x = Math.Max(work.Left + 12, Math.Min(x, work.Right - Width - 12));
            y = Math.Max(work.Top + 12, Math.Min(y, work.Bottom - Height - 12));
            Location = new Point(x, y);
        }

        internal static void SetAnchor(Form form)
        {
            anchorForm = form;
        }

        private void ApplyDeviceScale()
        {
            try
            {
                using (Graphics graphics = CreateGraphics())
                {
                    scale = Math.Max(1F, graphics.DpiX / 96F);
                }
            }
            catch
            {
                scale = Math.Max(1F, DeviceDpi / 96F);
            }
            ClientSize = new Size(
                (int)Math.Round(DesignWidth * scale),
                (int)Math.Round(DesignHeight * scale));
            Invalidate();
        }

        /// <summary>
        /// Returns true when the window size changed and the caller should
        /// re-place the overlay beside the console.
        /// </summary>
        private bool ApplyPreferences()
        {
            int newOpacity = PerformanceOverlayPreference.Opacity;
            if (newOpacity != opacityPercent)
            {
                opacityPercent = newOpacity;
                Opacity = opacityPercent / 100.0;
            }

            BackColor = UiTheme.IsLight ? Color.FromArgb(248, 250, 253) : Color.FromArgb(12, 16, 22);
            PerformanceOverlayMode newMode = PerformanceOverlayPreference.Mode;
            if (newMode == mode)
            {
                Invalidate();
                return false;
            }

            mode = newMode;
            ApplyDeviceScale();
            return true;
        }

        internal static void ApplyPreference()
        {
            if (!PerformanceOverlayPreference.Enabled)
            {
                Shutdown();
                return;
            }
            try
            {
                bool created = false;
                if (current == null || current.IsDisposed)
                {
                    current = new PerformanceOverlayForm();
                    current.Show();
                    created = true;
                }
                else if (!current.Visible)
                {
                    current.Show();
                    created = true;
                }

                bool resized = current.ApplyPreferences();
                if (created || (resized && !current.userMoved))
                {
                    current.PlaceBesideConsole();
                }
            }
            catch
            {
                Shutdown();
            }
        }

        internal static void UpdateSnapshot(PerformanceOverlaySnapshot snapshot)
        {
            if (current == null || current.IsDisposed || !current.Visible)
            {
                return;
            }
            current.ApplySnapshot(snapshot);
        }

        internal static void Shutdown()
        {
            PerformanceOverlayForm form = current;
            current = null;
            if (form == null)
            {
                return;
            }
            try
            {
                form.Hide();
                form.Dispose();
            }
            catch
            {
            }
        }

        private void ApplySnapshot(PerformanceOverlaySnapshot value)
        {
            if (value == null)
            {
                return;
            }
            snapshot = value;
            Invalidate();
        }

        private static string FormatRate(double value)
        {
            if (value <= 0)
            {
                return "—";
            }
            return value >= 100
                ? value.ToString("0", CultureInfo.InvariantCulture)
                : value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string FormatPercent(double value)
        {
            if (value < 0)
            {
                return "—";
            }
            return Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        private static string FormatMemory(double usedMib, double totalMib)
        {
            if (totalMib <= 0)
            {
                return "—";
            }
            double usedGb = Math.Max(0, usedMib) / 1024.0;
            double totalGb = totalMib / 1024.0;
            return usedGb.ToString("0.0", CultureInfo.InvariantCulture) + "/" +
                   totalGb.ToString("0.0", CultureInfo.InvariantCulture) + "G";
        }

        private string StateText()
        {
            if (!snapshot.ServiceRunning)
            {
                return UiLanguage.T("服务未运行", "Stopped");
            }
            if (!snapshot.Loaded)
            {
                return UiLanguage.T("模型加载中", "Loading model");
            }
            if (snapshot.DecodeLive)
            {
                return UiLanguage.T("生成中", "Generating");
            }
            if (snapshot.PrefillLive)
            {
                return UiLanguage.T("预填充中", "Prefilling");
            }
            return UiLanguage.T("空闲", "Idle");
        }

        private Color StateColor()
        {
            if (!snapshot.ServiceRunning || (!snapshot.Loaded && !snapshot.DecodeLive))
            {
                return UiTheme.Ink(Color.FromArgb(125, 138, 153));
            }
            if (snapshot.DecodeLive || snapshot.PrefillLive)
            {
                return UiTheme.Ink(Color.FromArgb(246, 183, 89));
            }
            return UiTheme.Ink(Color.FromArgb(137, 150, 164));
        }

        private static string RamText()
        {
            double totalMib;
            double freeMib;
            if (!SystemMemory.TryRead(out totalMib, out freeMib))
            {
                return "—";
            }
            return FormatMemory(totalMib - freeMib, totalMib);
        }

        private static string PowerText(PerformanceOverlaySnapshot value)
        {
            string text = "";
            if (value.GpuTemp >= 0)
            {
                text = Math.Round(value.GpuTemp).ToString("0", CultureInfo.InvariantCulture) + "°C";
            }
            if (value.GpuPower >= 0)
            {
                if (text.Length > 0) text += " · ";
                text += Math.Round(value.GpuPower).ToString("0", CultureInfo.InvariantCulture) + "W";
            }
            return text.Length == 0 ? "—" : text;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Point before = Location;
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
                if (Location != before)
                {
                    userMoved = true;
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = Cursors.SizeAll;
            base.OnMouseMove(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.ScaleTransform(scale, scale);
            graphics.Clear(UiTheme.IsLight ? Color.FromArgb(248, 250, 253) : Color.FromArgb(12, 16, 22));

            using (GraphicsPath border = Rounded(
                new RectangleF(0, 0, DesignWidth - 1, DesignHeight - 1), 12))
            using (var pen = new Pen(UiTheme.Border(Color.FromArgb(62, 75, 89))))
            {
                graphics.DrawPath(pen, border);
            }

            if (mode != PerformanceOverlayMode.Compact)
            {
                using (var accent = new Pen(
                    UiTheme.IsLight ? Color.FromArgb(217, 138, 22) : Color.FromArgb(240, 166, 58), 2F))
                {
                    graphics.DrawLine(accent, 14, 38, DesignWidth - 14, 38);
                }
                Draw(graphics, UiLanguage.T("Basalt 性能", "Basalt Perf"), TitleFont,
                    UiTheme.Ink(Color.FromArgb(235, 239, 244)), 14, 9, DesignWidth - 28);
            }

            switch (mode)
            {
                case PerformanceOverlayMode.Speed:
                    DrawSpeedBlock(graphics, true, true, 48, 63, 110, 132);
                    break;
                case PerformanceOverlayMode.Hardware:
                    DrawRows(graphics, 54, 0, 5);
                    break;
                case PerformanceOverlayMode.Compact:
                    DrawSpeedBlock(graphics, true, true, 12, 27, 76, 100);
                    DrawRows(graphics, 122, 2, 2);
                    break;
                default:
                    DrawSpeedBlock(graphics, true, true, 48, 63, 110, 154);
                    DrawContextLine(graphics, 132);
                    using (var divider = new Pen(UiTheme.Border(Color.FromArgb(38, 47, 58))))
                    {
                        graphics.DrawLine(divider, 14, 178, DesignWidth - 14, 178);
                    }
                    DrawRows(graphics, 190, 0, 5);
                    break;
            }
        }

        private void DrawSpeedBlock(Graphics graphics, bool includePrefill, bool includeState,
            float captionY, float speedY, float prefillY, float stateY)
        {
            double decode = snapshot.DecodeTokS;
            bool decodeLive = snapshot.DecodeLive && decode > 0;
            string decodeText = FormatRate(decode);
            Draw(graphics,
                decodeLive
                    ? UiLanguage.T("生成速度", "Decode")
                    : (decode > 0 ? UiLanguage.T("上次生成速度", "Last decode") : UiLanguage.T("生成速度", "Decode")),
                CaptionFont, UiTheme.Ink(Color.FromArgb(137, 150, 164)), 14, captionY, DesignWidth - 28);

            Color speedColor = decodeLive
                ? UiTheme.Ink(Color.FromArgb(246, 183, 89))
                : (decode > 0 ? UiTheme.Ink(Color.FromArgb(226, 232, 240)) : UiTheme.Ink(Color.FromArgb(125, 138, 153)));
            Draw(graphics, decodeText, SpeedFont, speedColor, 13, speedY, DesignWidth - 40);
            if (decode > 0)
            {
                SizeF measured = graphics.MeasureString(decodeText, SpeedFont);
                Draw(graphics, "tok/s", UnitFont, UiTheme.Ink(Color.FromArgb(137, 150, 164)),
                    18 + measured.Width, speedY + 20, 54);
            }

            if (includePrefill)
            {
                string prefillPrefix = UiLanguage.T("预填充  ", "Prefill  ");
                Draw(graphics,
                    snapshot.PrefillAvailable
                        ? prefillPrefix + FormatRate(snapshot.PrefillTokS) + " tok/s"
                        : prefillPrefix + "—",
                    CaptionFont,
                    snapshot.PrefillLive
                        ? UiTheme.Ink(Color.FromArgb(246, 183, 89))
                        : UiTheme.Ink(Color.FromArgb(137, 150, 164)),
                    14, prefillY, DesignWidth - 28);
            }

            if (includeState)
            {
                Draw(graphics, StateText(), CaptionFont, StateColor(), 14, stateY,
                    DesignWidth - 28);
            }
        }

        private void DrawContextLine(Graphics graphics, float y)
        {
            string prefix = UiLanguage.T("上下文  ", "Context  ");
            string text = snapshot.ContextMax > 0
                ? prefix + FormatTokenCompact(snapshot.ContextUsed) + " / " +
                    FormatContextMax(snapshot.ContextMax)
                : prefix + "—";
            Draw(graphics, text, CaptionFont, UiTheme.Ink(Color.FromArgb(137, 150, 164)),
                14, y, DesignWidth - 28);
        }

        private static string FormatTokenCompact(long value)
        {
            if (value <= 0)
            {
                return "0";
            }
            if (value >= 1000000)
            {
                return (value / 1000000d).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            }
            if (value >= 1000)
            {
                return (value / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            }
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string FormatContextMax(long value)
        {
            if (value <= 0)
            {
                return "0";
            }
            if (value >= 1000000)
            {
                return (value / 1000000d).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            }
            if (value >= 100000)
            {
                return Math.Round(value / 1000d).ToString("0", CultureInfo.InvariantCulture) + "K";
            }
            if (value >= 1000)
            {
                return (value / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            }
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private void DrawRows(Graphics graphics, float startY, int firstIndex, int count)
        {
            string[] labels =
            {
                "GPU",
                "CPU",
                UiLanguage.T("显存", "VRAM"),
                UiLanguage.T("内存", "RAM"),
                UiLanguage.T("温度", "Temp")
            };
            string[] values =
            {
                FormatPercent(snapshot.GpuPercent),
                FormatPercent(snapshot.CpuPercent),
                FormatMemory(snapshot.GpuUsedMib, snapshot.GpuTotalMib),
                RamText(),
                PowerText(snapshot)
            };
            for (int i = 0; i < count; i++)
            {
                int index = firstIndex + i;
                DrawRow(graphics, labels[index], values[index], startY + i * 26);
            }
        }

        private void DrawRow(Graphics graphics, string label, string value, float y)
        {
            Draw(graphics, label, RowLabelFont, UiTheme.Ink(Color.FromArgb(137, 150, 164)), 14, y, 58);
            Draw(graphics, value, RowValueFont, UiTheme.Ink(Color.FromArgb(218, 226, 235)),
                64, y, DesignWidth - 78, StringAlignment.Far);
        }

        private static void Draw(Graphics graphics, string text, Font font, Color color,
            float x, float y, float width)
        {
            Draw(graphics, text, font, color, x, y, width, StringAlignment.Near);
        }

        private static void Draw(Graphics graphics, string text, Font font, Color color,
            float x, float y, float width, StringAlignment alignment)
        {
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat(StringFormatFlags.NoWrap))
            {
                format.Alignment = alignment;
                format.LineAlignment = StringAlignment.Near;
                format.Trimming = StringTrimming.EllipsisCharacter;
                graphics.DrawString(text, font, brush,
                    new RectangleF(x, y, width, 64), format);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width <= 0 || Height <= 0)
            {
                return;
            }
            Region old = Region;
            using (GraphicsPath path = Rounded(
                new RectangleF(0, 0, Width, Height), 12F * scale))
            {
                Region = new Region(path);
            }
            if (old != null) old.Dispose();
        }

        private static GraphicsPath Rounded(RectangleF bounds, float radius)
        {
            float diameter = radius * 2F;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam,
            IntPtr lParam);
    }
}
