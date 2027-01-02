using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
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
        internal string Status;
        internal double RamUsedMib, RamTotalMib;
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
        // Reuse the console's last poll when enabling the overlay between ticks.
        private static PerformanceOverlaySnapshot latest;
        // Settings dialog preview state: takes effect immediately but is not
        // persisted until the user clicks Save.
        private static bool previewActive;
        private static bool previewEnabled;
        private static int previewOpacity = 90;
        private static PerformanceOverlayMode previewMode = PerformanceOverlayMode.All;

        private const float CornerRadius = 19f;
        private const int Samples = 24;
        private readonly float[] rates = new float[Samples + 1];
        private readonly float[] levels = new float[5];
        private float scroll = 1f;
        private bool sampled;
        private static readonly Font TitleFont = new Font("Segoe UI", 14F, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font CaptionFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Regular, GraphicsUnit.Pixel);
        private static readonly Font SpeedFont = new Font("Segoe UI", 39F, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font RowValueFont = new Font("Segoe UI", 13F, FontStyle.Bold, GraphicsUnit.Pixel);

        private PerformanceOverlaySnapshot snapshot = new PerformanceOverlaySnapshot();
        private PerformanceOverlayMode mode;
        private int opacityPercent;
        private float scale = 1F;
        private bool userMoved;
        private bool cloakedForFirstFrame;
        private bool windowShown;

        private PerformanceOverlayForm()
        {
            mode = previewActive ? previewMode : PerformanceOverlayPreference.Mode;
            opacityPercent = previewActive ? previewOpacity : PerformanceOverlayPreference.Opacity;

            Text = UiLanguage.T("Basalt 性能", "Basalt Perf");
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(DesignWidth, DesignHeight);
            BackColor = UiTheme.WindowBack;
            ForeColor = Color.FromArgb(235, 239, 244);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // The entire surface is presented through UpdateLayeredWindow.
        }

        private int DesignWidth
        {
            get
            {
                if (mode == PerformanceOverlayMode.Speed)
                {
                    return 144;
                }
                return mode == PerformanceOverlayMode.Compact ? 148 :
                    mode == PerformanceOverlayMode.Hardware ? 158 : 164;
            }
        }

        private int DesignHeight
        {
            get
            {
                switch (mode)
                {
                    case PerformanceOverlayMode.Speed: return 190;
                    case PerformanceOverlayMode.Hardware: return 228;
                    case PerformanceOverlayMode.Compact: return 218;
                    default: return 396;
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
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED: per-pixel alpha via UpdateLayeredWindow.
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiMotion.DisableWindowTransitions(Handle);
            if (!windowShown)
            {
                cloakedForFirstFrame = UiMotion.SetWindowCloaked(Handle, true);
            }
            ApplyDeviceScale();
        }

        protected override void OnShown(EventArgs e)
        {
            windowShown = true;
            UiMotion.PaintAndRevealCloakedWindow(this, ref cloakedForFirstFrame);
            base.OnShown(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            cloakedForFirstFrame = false;
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            }
            base.Dispose(disposing);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyDeviceScale();
            PlaceBesideConsole();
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

        private float FitScale(float dpi, Rectangle work)
        {
            return Math.Min(Math.Max(1f, dpi / 96f),
                Math.Max(0.5f, (work.Height - 24f) / DesignHeight));
        }

        private void ApplyDeviceScale()
        {
            scale = FitScale(UiScale.Dpi(this), Screen.FromControl(this).WorkingArea);
            ClientSize = new Size(
                (int)Math.Round(DesignWidth * scale),
                (int)Math.Round(DesignHeight * scale));
            Invalidate();
        }

        private void KeepOnScreen()
        {
            Rectangle work = Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Max(work.Left, Math.Min(Left, work.Right - Width)),
                Math.Max(work.Top, Math.Min(Top, work.Bottom - Height)));
        }

        protected override void WndProc(ref Message m)
        {
            const int DpiChanged = 0x02E0;
            if (m.Msg == DpiChanged && m.LParam != IntPtr.Zero)
            {
                Point next = new Point(Marshal.ReadInt32(m.LParam), Marshal.ReadInt32(m.LParam, 4));
                scale = FitScale(m.WParam.ToInt64() & 0xffff, Screen.FromPoint(next).WorkingArea);
                SetBounds(next.X, next.Y,
                    (int)Math.Round(DesignWidth * scale), (int)Math.Round(DesignHeight * scale));
                KeepOnScreen();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if ((m.Msg == 0x007E || m.Msg == 0x001A) && IsHandleCreated && Visible)
            {
                ApplyDeviceScale();
                KeepOnScreen();
            }
        }

        private bool ApplyPreferences()
        {
            Text = UiLanguage.T("Basalt 性能", "Basalt Perf");
            int newOpacity = previewActive ? previewOpacity : PerformanceOverlayPreference.Opacity;
            if (newOpacity != opacityPercent)
            {
                opacityPercent = newOpacity;
                Invalidate();
            }

            BackColor = UiTheme.WindowBack;
            PerformanceOverlayMode newMode = previewActive ? previewMode : PerformanceOverlayPreference.Mode;
            if (newMode == mode)
            {
                Invalidate();
                return false;
            }

            mode = newMode;
            ApplyDeviceScale();
            return true;
        }

        internal static void Preview(bool enabled, int opacity, PerformanceOverlayMode mode)
        {
            previewActive = true;
            previewEnabled = enabled;
            previewOpacity = Math.Max(40, Math.Min(100, opacity));
            previewMode = mode;
            ApplyPreference();
        }

        internal static void ClearPreview()
        {
            previewActive = false;
        }

        internal static void PreviewOpacity(int percent)
        {
            PerformanceOverlayForm form = current;
            if (form == null || form.IsDisposed)
            {
                return;
            }
            int clamped = Math.Max(40, Math.Min(100, percent));
            form.opacityPercent = clamped;
            form.Invalidate();
        }

        internal static void ApplyPreference()
        {
            if (!(previewActive ? previewEnabled : PerformanceOverlayPreference.Enabled))
            {
                Shutdown();
                return;
            }
            try
            {
                if (current == null || current.IsDisposed)
                {
                    current = new PerformanceOverlayForm();
                    if (latest != null) current.ApplySnapshot(latest);
                    current.Show();
                    return;
                }

                bool resized = current.ApplyPreferences();
                if (resized && !current.userMoved) current.PlaceBesideConsole();
                else if (resized) current.KeepOnScreen();
                if (!current.Visible)
                {
                    if (latest != null) current.ApplySnapshot(latest);
                    current.Show();
                }
            }
            catch
            {
                Shutdown();
            }
        }

        internal static void UpdateSnapshot(PerformanceOverlaySnapshot snapshot)
        {
            latest = snapshot;
            if (current == null || current.IsDisposed || !current.Visible)
            {
                return;
            }
            current.ApplySnapshot(snapshot);
        }

        internal static void ShowStarting()
        {
            UpdateSnapshot(new PerformanceOverlaySnapshot { Status = "starting" });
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
            // Keep painting independent of system queries and polling. A missing
            // server RAM sample falls back to one local read per snapshot.
            double total, free;
            if (value.RamTotalMib <= 0 && SystemMemory.TryRead(out total, out free))
            {
                value.RamTotalMib = total;
                value.RamUsedMib = Math.Max(0, total - free);
            }
            bool reset = !value.Loaded || !value.ServiceRunning || snapshot.ModelName != value.ModelName;
            snapshot = value;
            if (reset) Array.Clear(rates, 0, rates.Length);
            Array.Copy(rates, 1, rates, 0, Samples);
            rates[Samples] = value.ServiceRunning && value.Loaded && value.DecodeLive && value.DecodeTokS > 0 && value.DecodeTokS < float.MaxValue
                ? (float)value.DecodeTokS : 0;
            float[] targets = {
                Ratio(value.GpuPercent, 100), Ratio(value.CpuPercent, 100),
                Ratio(value.GpuUsedMib, value.GpuTotalMib), Ratio(value.RamUsedMib, value.RamTotalMib),
                Ratio(value.ContextUsed, value.ContextMax)
            };
            bool changed = false;
            for (int i = 0; i < targets.Length; i++)
                changed |= Math.Abs(targets[i] - levels[i]) > 0.001f;
            UiMotion.Stop(this, "overlay-sample");
            bool plot = mode == PerformanceOverlayMode.All || mode == PerformanceOverlayMode.Speed;
            if (sampled && (changed || (plot && Array.Exists(rates, x => x > 0))))
            {
                var from = (float[])levels.Clone();
                scroll = 0;
                UiMotion.Animate(this, "overlay-sample", 0, 1, 220, delegate(float t)
                {
                    scroll = t;
                    for (int i = 0; i < levels.Length; i++) levels[i] = from[i] + (targets[i] - from[i]) * t;
                    Invalidate();
                }, UiMotionCurve.Windows11Standard);
            }
            else
            {
                Array.Copy(targets, levels, levels.Length);
                scroll = 1;
            }
            sampled = true;
            Invalidate();
        }

        private static float Ratio(double used, double total)
        {
            return total > 0 && used > 0 ? (float)Math.Min(1d, used / total) : 0;
        }

        private static string FormatRate(double value)
        {
            if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value))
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
            if (totalMib <= 0 || usedMib < 0)
            {
                return "—";
            }
            double usedGb = Math.Max(0, usedMib) / 1024.0;
            double totalGb = totalMib / 1024.0;
            string format = totalGb >= 100 ? "0.#" : "0.0";
            return usedGb.ToString(format, CultureInfo.InvariantCulture) + " / " +
                   totalGb.ToString("0.#", CultureInfo.InvariantCulture) + "G";
        }

        private bool Failed
        {
            get { return snapshot.Status == "failed" || snapshot.Status == "error"; }
        }

        private string StateText()
        {
            if (snapshot.Status == "starting") return UiLanguage.T("启动中", "Starting");
            if (!snapshot.ServiceRunning) return UiLanguage.T("未运行", "Offline");
            if (snapshot.Status == "unresponsive") return UiLanguage.T("未响应", "No reply");
            if (Failed) return UiLanguage.T("加载失败", "Failed");
            if (snapshot.Status == "loading") return UiLanguage.T("加载中", "Loading");
            if (!snapshot.Loaded) return UiLanguage.T("已卸载", "Unloaded");
            if (snapshot.DecodeLive) return UiLanguage.T("解码中", "Decoding");
            if (snapshot.PrefillLive) return UiLanguage.T("预填充中", "Prefilling");
            return UiLanguage.T("空闲", "Idle");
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
                    KeepOnScreen();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                ShowQuickMenu();
            }
        }

        private void ShowQuickMenu()
        {
            string[] labels =
            {
                UiLanguage.T("全部信息", "All metrics"),
                UiLanguage.T("仅速度", "Speed only"),
                UiLanguage.T("仅硬件", "Hardware only"),
                UiLanguage.T("精简模式", "Compact"),
                UiLanguage.T("隐藏悬浮窗", "Hide overlay")
            };
            int selectedIndex = mode == PerformanceOverlayMode.Speed ? 1
                : (mode == PerformanceOverlayMode.Hardware ? 2
                : (mode == PerformanceOverlayMode.Compact ? 3 : 0));
            OptionPopup.ShowToggle(this, labels, new string[0], selectedIndex, delegate(int index)
            {
                if (index < 0 || index >= labels.Length) return;
                if (index == 4)
                {
                    if (previewActive)
                    {
                        previewEnabled = false;
                    }
                    else
                    {
                        PerformanceOverlayPreference.Save(false, opacityPercent, mode);
                    }
                    ApplyPreference();
                    return;
                }
                PerformanceOverlayMode next = index == 1 ? PerformanceOverlayMode.Speed
                    : (index == 2 ? PerformanceOverlayMode.Hardware
                    : (index == 3 ? PerformanceOverlayMode.Compact : PerformanceOverlayMode.All));
                if (previewActive)
                {
                    previewMode = next;
                }
                else
                {
                    PerformanceOverlayPreference.Save(true, opacityPercent, next);
                }
                ApplyPreference();
            }, this);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = Cursors.SizeAll;
            base.OnMouseMove(e);
        }

        private static Color Ink { get { return DashboardPalette.Ink; } }
        private static Color Muted { get { return DashboardPalette.Muted; } }
        private static Color Signal { get { return DashboardPalette.Accent; } }
        private static Color Track { get { return DashboardPalette.Track; } }

        private int BackgroundAlpha
        {
            get
            {
                int percent = Math.Max(40, Math.Min(100, opacityPercent));
                return (int)Math.Round(255 * percent / 100.0);
            }
        }

        internal Bitmap RenderFrame()
        {
            int width = Math.Max(1, ClientSize.Width);
            int height = Math.Max(1, ClientSize.Height);
            var frame = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                g.ScaleTransform(scale, scale);
                int alpha = BackgroundAlpha;
                var face = new RectangleF(0.55f, 0.55f, DesignWidth - 1.1f, DesignHeight - 1.1f);
                using (var path = Rounded(face, CornerRadius - 0.5f))
                using (var fill = new SolidBrush(Color.FromArgb(alpha, DashboardPalette.CardBack)))
                using (var edge = new Pen(Color.FromArgb(Math.Min(255, alpha + 70), DashboardPalette.Line)))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(edge, path);
                }
                DrawHeader(g);
                if (mode == PerformanceOverlayMode.Hardware)
                {
                    Hardware(g, 50);
                }
                else
                {
                    bool compact = mode == PerformanceOverlayMode.Compact;
                    DrawSpeed(g, compact);
                    if (compact)
                    {
                        Rule(g, 137);
                        Meter(g, 2, 146);
                        Meter(g, 3, 178);
                    }
                    else if (mode == PerformanceOverlayMode.All)
                    {
                        Pair(g, UiLanguage.T("上下文", "Context"), snapshot.ContextMax > 0
                            ? FormatTokenCompact(snapshot.ContextUsed) + " / " + FormatContextMax(snapshot.ContextMax)
                            : "—", 178, Ink);
                        Gauge(g, 201, levels[4], Signal);
                        Rule(g, 217);
                        Hardware(g, 226);
                    }
                }
            }
            return frame;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!IsHandleCreated || IsDisposed)
            {
                return;
            }
            using (Bitmap frame = RenderFrame())
            {
                if (Visible) PresentLayered(frame);
            }
        }

        private void PresentLayered(Bitmap frame)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                return;
            }
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = frame.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var destination = new NativePoint { X = Left, Y = Top };
                var size = new NativeSize { Width = frame.Width, Height = frame.Height };
                var source = new NativePoint();
                var blend = new BlendFunction
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1
                };
                UpdateLayeredWindow(Handle, screenDc, ref destination, ref size, memDc,
                    ref source, 0, ref blend, 0x02);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void DrawHeader(Graphics g)
        {
            Color dot = snapshot.Status == "starting" ? DashboardPalette.Warning : !snapshot.ServiceRunning ? Muted :
                Failed || snapshot.Status == "unresponsive" ? DashboardPalette.Red :
                !snapshot.Loaded ? Muted : DashboardPalette.Green;
            using (var inner = new SolidBrush(dot))
            {
                g.FillEllipse(inner, 14, 18, 6, 6);
            }
            TextLine(g, "Basalt", TitleFont, Ink, 27, 10, 45, 21, false);
            TextLine(g, StateText(), CaptionFont, Muted, 74, 11, DesignWidth - 87, 20, true);
            Rule(g, 39);
        }

        private void Rule(Graphics g, float y)
        {
            using (var pen = new Pen(DashboardPalette.InnerLine)) g.DrawLine(pen, 14, y, DesignWidth - 14, y);
        }

        private bool DecodeStageLive
        {
            get { return snapshot.DecodeLive && snapshot.Loaded && snapshot.ServiceRunning; }
        }

        private void DrawSpeed(Graphics g, bool compact)
        {
            bool live = DecodeStageLive;
            string caption = !live && snapshot.DecodeTokS > 0
                ? UiLanguage.T("上次解码", "Last decode") : UiLanguage.T("解码速度", "Decode");
            TextLine(g, caption, CaptionFont, Muted, 14, 47, DesignWidth - 66, 17, false);
            TextLine(g, "tok/s", CaptionFont, Muted, DesignWidth - 53, 47, 39, 17, true);
            Color decodeColor = snapshot.DecodeTokS > 0 ? DashboardPalette.SpeedValue(live) : Muted;
            TextLine(g, FormatRate(snapshot.DecodeTokS), SpeedFont, decodeColor,
                12, 59, DesignWidth - 24, 48, false);
            if (!compact) Plot(g, 113, 32);
            bool prefillLive = snapshot.PrefillLive && snapshot.Loaded && snapshot.ServiceRunning;
            Color prefillColor = snapshot.PrefillAvailable && snapshot.PrefillTokS > 0
                ? DashboardPalette.SpeedValue(prefillLive) : Muted;
            Pair(g, UiLanguage.T("预填充", "Prefill"),
                snapshot.PrefillAvailable ? FormatRate(snapshot.PrefillTokS) + " tok/s" : "—",
                compact ? 110 : 155, prefillColor);
        }

        private void Plot(Graphics g, float top, float height)
        {
            float width = DesignWidth - 28f, bottom = top + height;
            Rule(g, bottom);
            float peak = 0;
            foreach (float v in rates) peak = Math.Max(peak, v);
            if (peak <= 0) return;
            bool live = DecodeStageLive;
            Color lineColor = DashboardPalette.SpeedLine(live);
            float dx = width / (Samples - 1);
            float x = 14 - dx * scroll;
            GraphicsState saved = g.Save();
            try
            {
                g.SetClip(new RectangleF(14, top - 2, width, height + 3), CombineMode.Intersect);
                using (var path = new GraphicsPath())
                using (var pen = new Pen(lineColor, 1.65f))
                using (var wash = new LinearGradientBrush(new RectangleF(14, top, width, height + 1),
                    Color.FromArgb(live ? 42 : 19, lineColor), Color.FromArgb(0, lineColor), 90f))
                {
                    float y = bottom - height * rates[0] / peak;
                    for (int i = 1; i < rates.Length; i++)
                    {
                        float next = bottom - height * rates[i] / peak;
                        path.AddBezier(x, y, x + dx * 0.25f, y, x + dx * 0.75f, next, x + dx, next);
                        x += dx;
                        y = next;
                    }
                    g.DrawPath(pen, path);
                    path.AddLine(x, y, x, bottom);
                    path.AddLine(x, bottom, 14 - dx * scroll, bottom);
                    path.CloseFigure();
                    g.FillPath(wash, path);
                }
            }
            finally { g.Restore(saved); }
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

        private void Hardware(Graphics g, float y)
        {
            for (int i = 0; i < 4; i++) Meter(g, i, y + i * 30);
            Pair(g, UiLanguage.T("温度", "Temp"), snapshot.GpuTemp < 0 ? "—" :
                Math.Round(snapshot.GpuTemp).ToString(CultureInfo.InvariantCulture) + " °C", y + 120, Ink);
            Pair(g, UiLanguage.T("功耗", "Power"), snapshot.GpuPower < 0 ? "—" :
                Math.Round(snapshot.GpuPower).ToString(CultureInfo.InvariantCulture) + " W", y + 141, Ink);
        }

        private void Meter(Graphics g, int index, float y)
        {
            string label = index == 0 ? "GPU" : index == 1 ? "CPU" :
                index == 2 ? UiLanguage.T("显存", "VRAM") : UiLanguage.T("内存", "RAM");
            string text = index == 0 ? FormatPercent(snapshot.GpuPercent) :
                index == 1 ? FormatPercent(snapshot.CpuPercent) :
                index == 2 ? FormatMemory(snapshot.GpuUsedMib, snapshot.GpuTotalMib) :
                FormatMemory(snapshot.RamUsedMib, snapshot.RamTotalMib);
            Pair(g, label, text, y, Ink);
            Color normal = DashboardPalette.Second;
            Gauge(g, y + 20, levels[index], index == 0 || index == 2 ? Signal : normal);
        }

        private void Gauge(Graphics g, float y, float amount, Color color)
        {
            float width = DesignWidth - 28;
            using (var pen = new Pen(Track, 2.6f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, 15, y, 13 + width, y);
                if (amount <= 0) return;
                pen.Color = color;
                g.DrawLine(pen, 15, y, 15 + amount * (width - 2), y);
            }
        }

        private void Pair(Graphics g, string label, string value, float y, Color color)
        {
            float split = UiLanguage.English ? 58 : 51;
            TextLine(g, label, CaptionFont, Muted, 14, y, split - 16, 17, false);
            TextLine(g, value, RowValueFont, color, split, y, DesignWidth - 14 - split, 17, true);
        }

        // Fit the entire value, including its unit. Ellipses on telemetry can
        // turn 1234 into 12 and are especially misleading on a tiny display.
        private static void TextLine(Graphics g, string text, Font font, Color color,
            float x, float y, float width, float height, bool right)
        {
            using (var ink = new SolidBrush(color))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                format.Alignment = right ? StringAlignment.Far : StringAlignment.Near;
                format.LineAlignment = StringAlignment.Center;
                SizeF measured = g.MeasureString(text, font, PointF.Empty, format);
                var box = new RectangleF(x, y, width, height);
                float fit = Math.Min(width / Math.Max(1, measured.Width), height / Math.Max(1, measured.Height));
                if (fit >= 1) g.DrawString(text, font, ink, box, format);
                else
                {
                    using (var small = new Font(font.FontFamily, font.Size * fit * 0.98f, font.Style, GraphicsUnit.Pixel))
                        g.DrawString(text, small, ink, box, format);
                }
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
                new RectangleF(0, 0, Width, Height), CornerRadius * scale))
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

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam,
            IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref NativePoint pptDst, ref NativeSize psize, IntPtr hdcSrc,
            ref NativePoint pptSrc, int crKey, ref BlendFunction pblend, int dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
