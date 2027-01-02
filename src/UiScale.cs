using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal static class UiScale
    {
        private static bool appIconLoaded;
        private static Icon appIcon;

        internal static Icon AppIcon
        {
            get
            {
                if (!appIconLoaded)
                {
                    appIconLoaded = true;
                    try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                    catch { appIcon = null; }
                }
                return appIcon;
            }
        }

        internal static float Fit(int dpi, Size design, Size available)
        {
            return Fit(dpi / 96f, design, available);
        }

        internal static float Fit(float requested, Size design, Size available)
        {
            return Math.Min(requested, Math.Min(
                Math.Max(1, available.Width) / (float)design.Width,
                Math.Max(1, available.Height) / (float)design.Height));
        }

        internal static float For(Control control)
        {
            var form = control.FindForm() as ScaledForm;
            return form == null ? 1f : form.EffectiveScale;
        }

        internal static Font FontFor(Control control, Font designFont)
        {
            var form = control.FindForm() as ScaledForm;
            return form == null ? designFont : form.ScaledFont(designFont);
        }

        internal static Font CreateFont(string family, float points, FontStyle style, float scale)
        {
            return new Font(family, points * (96f / 72f) * scale, style, GraphicsUnit.Pixel);
        }

        internal static int Dpi(Control control)
        {
            try
            {
                int dpi = GetDpiForWindow(control.Handle);
                if (dpi > 0)
                {
                    return dpi;
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            return Math.Max(96, control.DeviceDpi);
        }

        [DllImport("user32.dll")]
        private static extern int GetDpiForWindow(IntPtr hwnd);
    }

    internal abstract class ScaledForm : Form
    {
        private readonly List<ControlLayout> layouts = new List<ControlLayout>();
        private Dictionary<Font, Font> fonts = new Dictionary<Font, Font>();
        private Size designSize;
        private Font designFont;
        private bool refreshQueued;
        private bool fitPositionOnRefresh;
        private bool applyingScale;
        private bool windowShown;
        private bool cloakedForFirstFrame;
        private bool firstVisiblePainted;
        private bool closingFadeActive;
        private bool closingFadeDone;
        private bool closeFadeLayered;
        private DialogResult pendingCloseResult;
        private bool? appliedWindowThemeLight;
        internal bool HasBeenShown { get { return windowShown; } }
        internal bool IsClosingFadeActive { get { return closingFadeActive; } }
        protected virtual bool UseNativeOpenTransition { get { return true; } }
        private bool ShouldUseNativeTransition
        {
            get { return UseNativeOpenTransition && !TrayHost.Background && UiMotion.Enabled; }
        }
        private int layoutEpoch;
        private UiScaleSnapshotOverlay zoomOverlay;
        private Rectangle zoomTargetBounds;
        private bool zoomAnimating;
        internal float EffectiveScale { get; private set; }
        internal string TrayStatus;
        protected internal virtual bool AllowCloseToTray { get { return true; } }
        // User zoom is a multiplier on the DPI scale. A window that must keep
        // its designed size regardless of the zoom setting overrides this.
        protected internal virtual float UiZoomFactor { get { return UiZoom.Factor; } }
        protected override bool ShowWithoutActivation { get { return TrayHost.Background; } }

        protected ScaledForm()
        {
            EffectiveScale = 1f;
            SetStyle(ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // Compose the whole window instead of letting each child
                // paint directly to the screen. This removes the one-frame
                // tearing, stray old text and overlapping leftovers that show
                // up while scaled layouts and status values are replaced.
                cp.ExStyle |= 0x02000000;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            appliedWindowThemeLight = null;
            firstVisiblePainted = false;
            // Secondary dialogs use native Windows 11 DWM scale+fade transitions
            // paired with synchronous first-frame painting in SetVisibleCore(true).
            // The main window (and background/tray launches) stay cloaked until
            // fully painted so cold startup never flashes an empty frame.
            if (ShouldUseNativeTransition)
            {
                UiMotion.EnableWindowTransitions(Handle);
                cloakedForFirstFrame = false;
            }
            else
            {
                UiMotion.DisableWindowTransitions(Handle);
                if (!windowShown)
                {
                    cloakedForFirstFrame = UiMotion.SetWindowCloaked(Handle, true);
                }
            }
            ApplyWindowTheme(false);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value)
            {
                if (closingFadeActive)
                {
                    UiMotion.Stop(this, "form-close-fade");
                }
                closingFadeActive = false;
                closingFadeDone = false;
                if (closeFadeLayered && IsHandleCreated)
                {
                    closeFadeLayered = false;
                    UiMotion.RestoreOpaque(Handle);
                }
            }
            if (!value && windowShown && IsHandleCreated)
            {
                // Disable DWM fade-out right before hiding or dismissing a
                // modal dialog so it never leaves a semi-transparent ghost
                // over the owner window.
                UiMotion.DisableWindowTransitions(Handle);
            }
            base.SetVisibleCore(value);
            if (value && !firstVisiblePainted && IsHandleCreated && Visible &&
                !cloakedForFirstFrame && !TrayHost.Background)
            {
                firstVisiblePainted = true;
                UiMotion.PaintWindowSynchronously(this);
            }
        }

        internal void ApplyWindowTheme()
        {
            ApplyWindowTheme(windowShown && Visible);
        }

        protected virtual bool EnableDarkAmberGlow { get { return true; } }
        protected virtual Size MinimumDesignSize { get { return designSize; } }
        protected Size CurrentLogicalDesignSize { get { return designSize; } }

        protected void UpdateDesignHeight(int logicalHeight)
        {
            if (logicalHeight <= 0) return;
            if (designFont == null)
            {
                ClientSize = new Size(ClientSize.Width, logicalHeight);
                return;
            }
            designSize = new Size(designSize.Width, logicalHeight);
            ClientSize = new Size(ClientSize.Width, Pixels(logicalHeight, EffectiveScale));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (EnableDarkAmberGlow && B3Backdrop.ShouldPaintDarkGlow)
            {
                B3Backdrop.PaintDialogGlow(e.Graphics, ClientRectangle, EffectiveScale);
            }
        }

        protected virtual Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected virtual Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected virtual Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }

        internal void ApplyWindowTheme(bool flush)
        {
            if (!IsHandleCreated) return;
            bool isLight = UiTheme.IsLight;
            if (appliedWindowThemeLight.HasValue && appliedWindowThemeLight.Value == isLight) return;
            try
            {
                int enabled = isLight ? 0 : 1;
                // Windows 10 20H1+; 19 is the older fallback.
                if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
                }

                // Windows 11: match the non-client caption and text to the
                // active app surface so sub-windows never flash the opposite bar.
                int caption = ColorTranslator.ToWin32(WindowCaptionBackColor);
                DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
                int captionText = ColorTranslator.ToWin32(WindowCaptionTextColor);
                DwmSetWindowAttribute(Handle, 36, ref captionText, sizeof(int));
                int border = ColorTranslator.ToWin32(WindowCaptionBorderColor);
                DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
                appliedWindowThemeLight = isLight;
                // Make sure live theme changes commit before the next frame.
                // Skip during initial load while the window is still cloaked.
                if (flush && Visible && !cloakedForFirstFrame)
                {
                    DwmFlush();
                }
            }
            catch
            {
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        protected override void OnLoad(EventArgs e)
        {
            UiPaint.Suspend(this);
            try
            {
                if (designFont == null)
                {
                    designSize = ClientSize;
                    designFont = Font;
                    CaptureLayout(this);
                    ApplyUiScale(Owner ?? this, true, null, null);
                }
                UiTheme.ApplyToForm(this);
                base.OnLoad(e);
            }
            finally
            {
                UiPaint.Resume(this);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            // The first layout pass publishes one complete frame. Any queued
            // location/DPI refresh from before the window appeared must not
            // re-run after it is visible, otherwise the window visibly jumps
            // or repaints immediately after opening.
            layoutEpoch++;
            refreshQueued = false;
            fitPositionOnRefresh = false;
            windowShown = true;
            // Keep native Win11 transitions enabled for dialogs when allowed;
            // keep main/background windows disabled so startup and tray hide stay clean.
            if (ShouldUseNativeTransition)
            {
                UiMotion.EnableWindowTransitions(Handle);
            }
            else
            {
                UiMotion.DisableWindowTransitions(Handle);
            }
            TrayHost.Shown(this);
            if (cloakedForFirstFrame)
            {
                if (TrayHost.Background)
                {
                    // The window was immediately tucked into the system tray
                    // (for example on --minimized startup). Drop the DWM cloak
                    // while hidden so later tray restore paints cleanly without
                    // ever flashing a frame at boot.
                    UiMotion.SetWindowCloaked(Handle, false);
                    cloakedForFirstFrame = false;
                }
                else
                {
                    // Synchronously paint and uncloak before subclass Shown handlers
                    // run so the first visible frame is always 100% populated.
                    firstVisiblePainted = UiMotion.PaintAndRevealCloakedWindow(this, ref cloakedForFirstFrame);
                }
            }
            else if (!firstVisiblePainted && IsHandleCreated && Visible && !TrayHost.Background)
            {
                firstVisiblePainted = true;
                UiMotion.PaintWindowSynchronously(this);
            }
            base.OnShown(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && windowShown && cloakedForFirstFrame)
            {
                firstVisiblePainted = UiMotion.PaintAndRevealCloakedWindow(this, ref cloakedForFirstFrame);
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            cloakedForFirstFrame = false;
            firstVisiblePainted = false;
            closeFadeLayered = false;
            closingFadeActive = false;
            closingFadeDone = false;
            appliedWindowThemeLight = null;
            base.OnHandleDestroyed(e);
        }

        internal Font ScaledFont(Font source)
        {
            if (designFont == null)
            {
                return source;
            }

            Font result;
            if (!fonts.TryGetValue(source, out result))
            {
                result = UiScale.CreateFont(source.Name, source.SizeInPoints, source.Style, EffectiveScale);
                fonts.Add(source, result);
            }
            return result;
        }

        private void CaptureLayout(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                // B3 pages own their font cache; the host must never retain and
                // later re-apply a page font that ApplyHostScale may dispose.
                Font ownFont = child is B3PageControl || child.Font.Equals(parent.Font) ? null : child.Font;
                layouts.Add(new ControlLayout(child, ownFont));
                if (!(child is SetupInput) && !(child is B3PageControl))
                {
                    CaptureLayout(child);
                }
            }
        }

        internal static void RefreshAllOpenForms()
        {
            var open = new List<Form>();
            foreach (Form form in Application.OpenForms)
            {
                open.Add(form);
            }
            foreach (Form form in open)
            {
                var scaled = form as ScaledForm;
                if (scaled != null && !scaled.IsDisposed && scaled.IsHandleCreated)
                {
                    scaled.RefreshUiScale(true, true);
                }
            }
        }

        internal void RefreshUiScale()
        {
            RefreshUiScale(false, false);
        }

        private void RefreshUiScale(bool fitPosition, bool animate = false)
        {
            if (designFont != null && IsHandleCreated && WindowState != FormWindowState.Minimized)
            {
                ApplyUiScale(this, false, null, null, fitPosition, animate);
            }
        }

        private float ComputeTargetScale(Control monitorSource, int? newDpi, out Rectangle work)
        {
            Size targetClient;
            return ComputeTargetScale(monitorSource, newDpi, out work, out targetClient);
        }

        private float ComputeTargetScale(Control monitorSource, int? newDpi, out Rectangle work, out Size targetLogicalClient)
        {
            work = Screen.FromControl(monitorSource).WorkingArea;
            Size chrome = SizeFromClientSize(Size.Empty);
            var available = new Size(work.Width - chrome.Width - 12, work.Height - chrome.Height - 12);
            float requested = (newDpi ?? UiScale.Dpi(monitorSource)) / 96f * UiZoomFactor;
            Size minDesign = MinimumDesignSize;
            if (minDesign.Width > 0 && minDesign.Height > 0 &&
                (minDesign.Width < designSize.Width || minDesign.Height < designSize.Height))
            {
                if (designSize.Width * requested <= available.Width &&
                    designSize.Height * requested <= available.Height)
                {
                    targetLogicalClient = designSize;
                    return requested;
                }
                if (minDesign.Width * requested <= available.Width &&
                    minDesign.Height * requested <= available.Height)
                {
                    int w = Math.Max(minDesign.Width, Math.Min(designSize.Width, (int)Math.Floor(available.Width / requested)));
                    int h = Math.Max(minDesign.Height, Math.Min(designSize.Height, (int)Math.Floor(available.Height / requested)));
                    targetLogicalClient = new Size(w, h);
                    return requested;
                }
                targetLogicalClient = minDesign;
                return UiScale.Fit(requested, minDesign, available);
            }
            targetLogicalClient = designSize;
            return UiScale.Fit(requested, designSize, available);
        }

        private void ApplyUiScale(Control monitorSource, bool initial, int? newDpi,
            Point? suggestedLocation, bool fitPosition = false, bool animate = false)
        {
            Rectangle work;
            Size targetLogical;
            float scale = ComputeTargetScale(monitorSource, newDpi, out work, out targetLogical);
            bool sizeChanged = initial || Math.Abs(scale - EffectiveScale) > 0.0001f;
            if (!sizeChanged && !suggestedLocation.HasValue && !fitPosition)
            {
                return;
            }

            UiPageTransition.Finish(this);
            if (zoomAnimating)
            {
                FinishUiZoomAnimation(true);
            }

            bool animateZoom = animate && !initial && sizeChanged && windowShown &&
                IsHandleCreated && Visible && !IsDisposed &&
                WindowState == FormWindowState.Normal && UiMotion.Enabled &&
                ClientSize.Width > 0 && ClientSize.Height > 0;
            Bitmap oldFrame = null;
            Size oldClientSize = ClientSize;
            if (animateZoom)
            {
                oldFrame = CaptureClientSnapshot();
                if (oldFrame == null)
                {
                    animateZoom = false;
                }
            }

            Size oldSize = Size;
            applyingScale = true;
            UiPaint.Suspend(this);
            try
            {
                if (sizeChanged)
                {
                    RescaleControls(scale, targetLogical);
                }

                if (initial)
                {
                    if (Owner != null)
                    {
                        CenterToParent();
                    }
                    else
                    {
                        CenterToScreen();
                    }
                    // WinForms would otherwise apply StartPosition once more
                    // when the handle becomes visible, moving the freshly
                    // scaled window a second time. We have just placed it.
                    StartPosition = FormStartPosition.Manual;
                }

                Point origin;
                if (suggestedLocation.HasValue)
                {
                    origin = suggestedLocation.Value;
                }
                else if (!initial && sizeChanged)
                {
                    origin = new Point(
                        Location.X + (oldSize.Width - Width) / 2,
                        Location.Y + (oldSize.Height - Height) / 2);
                }
                else
                {
                    origin = Location;
                }
                Location = new Point(
                    Math.Max(work.Left, Math.Min(origin.X, work.Right - Width)),
                    Math.Max(work.Top, Math.Min(origin.Y, work.Bottom - Height)));

                if (animateZoom && oldFrame != null)
                {
                    StartUiZoomAnimation(oldFrame, oldClientSize, Bounds);
                    oldFrame = null;
                }
            }
            finally
            {
                if (oldFrame != null)
                {
                    oldFrame.Dispose();
                }
                applyingScale = false;
                UiPaint.Resume(this);
            }
        }

        private Bitmap CaptureClientSnapshot()
        {
            try
            {
                var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height,
                    PixelFormat.Format32bppPArgb);
                bool captured;
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr hdc = graphics.GetHdc();
                    try
                    {
                        // PW_CLIENTONLY: print the live client content without
                        // the title bar or border, so the zoom overlay has no
                        // frame pixels to double up or jump at the end.
                        captured = PrintWindow(Handle, hdc, 1);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(hdc);
                    }
                }
                if (!captured)
                {
                    bitmap.Dispose();
                    return null;
                }
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint flags);

        private void StartUiZoomAnimation(Bitmap oldFrame, Size fromClientSize,
            Rectangle targetBounds)
        {
            // The window is already at its final bounds; only the captured
            // content zooms in place inside the new client area. Animating the
            // top-level Bounds every frame made Windows repaint the caption
            // and frame each tick and caused a soft-to-sharp snap at the end.
            var overlay = new UiScaleSnapshotOverlay(oldFrame, BackColor, fromClientSize);
            overlay.Location = Point.Empty;
            overlay.Size = ClientSize;
            overlay.Visible = true;
            Controls.Add(overlay);
            overlay.BringToFront();

            zoomOverlay = overlay;
            zoomTargetBounds = targetBounds;
            zoomAnimating = true;

            UiMotion.Animate(overlay, "form-zoom", 0f, 1f, UiMotion.ZoomMs,
                delegate(float amount)
                {
                    if (IsDisposed)
                    {
                        return;
                    }
                    if (WindowState != FormWindowState.Normal)
                    {
                        FinishUiZoomAnimation(false);
                        return;
                    }
                    if (zoomOverlay != null && !zoomOverlay.IsDisposed)
                    {
                        zoomOverlay.SetProgress(amount);
                    }
                    if (amount >= 0.999f)
                    {
                        FinishUiZoomAnimation(false);
                    }
                }, UiMotionCurve.Windows11Decelerate, true);
        }

        internal void FinishZoomForTheme()
        {
            FinishUiZoomAnimation(false);
        }

        private void FinishUiZoomAnimation(bool snapToTarget)
        {
            if (!zoomAnimating && zoomOverlay == null)
            {
                return;
            }
            Control overlay = zoomOverlay;
            zoomOverlay = null;
            zoomAnimating = false;
            if (overlay != null)
            {
                try { UiMotion.Stop(overlay, "form-zoom"); }
                catch { }
                try
                {
                    Control parent = overlay.Parent;
                    if (parent != null) parent.Controls.Remove(overlay);
                    overlay.Dispose();
                }
                catch { }
            }
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }
            if (snapToTarget && !Bounds.Equals(zoomTargetBounds))
            {
                bool previousApplying = applyingScale;
                applyingScale = true;
                try
                {
                    Bounds = zoomTargetBounds;
                }
                finally
                {
                    applyingScale = previousApplying;
                }
            }
            Invalidate(true);
        }

        private void CancelUiZoomAnimation()
        {
            if (!zoomAnimating && zoomOverlay == null)
            {
                return;
            }
            Control overlay = zoomOverlay;
            zoomOverlay = null;
            zoomAnimating = false;
            if (overlay != null)
            {
                try { UiMotion.Stop(overlay, "form-zoom"); }
                catch { }
                try
                {
                    Control parent = overlay.Parent;
                    if (parent != null) parent.Controls.Remove(overlay);
                    overlay.Dispose();
                }
                catch { }
            }
            zoomOverlay = null;
            zoomAnimating = false;
        }

        private void RescaleControls(float scale, Size targetLogical)
        {
            var previousFonts = fonts;
            fonts = new Dictionary<Font, Font>();
            EffectiveScale = scale;
            SuspendLayout();
            foreach (ControlLayout layout in layouts)
            {
                layout.Control.SuspendLayout();
            }
            try
            {
                Font = ScaledFont(designFont);
                // An earlier scale may have pinned MinimumSize to the old,
                // larger window. Clear it so a lower zoom can actually shrink
                // the form; the owner restores its own minimum afterwards.
                MinimumSize = Size.Empty;
                ClientSize = new Size(Pixels(targetLogical.Width, scale), Pixels(targetLogical.Height, scale));
                foreach (ControlLayout layout in layouts)
                {
                    layout.Apply(this, scale);
                }
                // An embedded B3 page owns its own captured design layout and
                // scales its children once through its host hook. Scaling the
                // page's inner controls here as well would double-apply both
                // size and WinForms anchor deltas, pushing anchored buttons
                // outside the page.
                foreach (ControlLayout layout in layouts)
                {
                    var page = layout.Control as B3PageControl;
                    if (page != null && !page.IsDisposed)
                    {
                        // A docked page must reach its final host size before its
                        // inner controls are scaled. Otherwise WinForms applies
                        // its Anchor delta after the manual 125% bounds are set
                        // and right/bottom controls move outside the page.
                        if (page.Dock == DockStyle.Fill && page.Parent != null)
                        {
                            page.Bounds = page.Parent.ClientRectangle;
                        }
                        page.ApplyHostScale(scale);
                    }
                }
            }
            finally
            {
                for (int i = layouts.Count - 1; i >= 0; i--)
                {
                    layouts[i].Control.ResumeLayout(true);
                }
                ResumeLayout(true);
                DisposeFonts(previousFonts);
            }
            Invalidate(true);
            OnUiScaleApplied();
        }

        /// <summary>
        /// Called after every control has its final scaled bounds. Subclasses
        /// that own scroll ranges or dynamic layout must recompute them here;
        /// OnResize fires while the controls are still being resized.
        /// </summary>
        protected virtual void OnUiScaleApplied()
        {
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            QueueScaleRefresh(false);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (windowShown && !applyingScale && zoomAnimating)
            {
                // A user resize during the short zoom gesture wins immediately;
                // otherwise the overlay would keep covering the old rectangle
                // and the scale refresh could be skipped until the next resize.
                FinishUiZoomAnimation(false);
            }
            if (windowShown && !applyingScale && !zoomAnimating && designFont != null &&
                IsHandleCreated && WindowState != FormWindowState.Minimized)
            {
                Rectangle work;
                float targetScale = ComputeTargetScale(this, null, out work);
                if (Math.Abs(targetScale - EffectiveScale) > 0.0001f)
                {
                    QueueScaleRefresh(true);
                }
            }
        }

        private void QueueScaleRefresh(bool fitPosition)
        {
            if (!windowShown || applyingScale || zoomAnimating || designFont == null ||
                !IsHandleCreated || IsDisposed)
            {
                return;
            }
            fitPositionOnRefresh |= fitPosition;
            if (refreshQueued)
            {
                return;
            }
            refreshQueued = true;
            int epoch = layoutEpoch;
            BeginInvoke(new Action(delegate
            {
                if (epoch != layoutEpoch || !windowShown)
                {
                    return;
                }
                bool fit = fitPositionOnRefresh;
                fitPositionOnRefresh = false;
                refreshQueued = false;
                RefreshUiScale(fit);
            }));
        }

        protected override void WndProc(ref Message message)
        {
            if (TrayHost.Handle(this, ref message)) { message.Result = IntPtr.Zero; return; }
            const int dpiChanged = 0x02E0;
            const int displayChanged = 0x007E;
            const int settingChanged = 0x001A;
            if (message.Msg == dpiChanged && designFont != null && !applyingScale &&
                WindowState != FormWindowState.Minimized)
            {
                if (zoomAnimating)
                {
                    FinishUiZoomAnimation(true);
                }
                int dpi = (int)(message.WParam.ToInt64() & 0xffff);
                Point location = new Point(Marshal.ReadInt32(message.LParam), Marshal.ReadInt32(message.LParam, 4));
                ApplyUiScale(this, false, dpi, location);
                QueueScaleRefresh(false);
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
            if (message.Msg == displayChanged || message.Msg == settingChanged)
            {
                if (message.Msg == settingChanged &&
                    UiTheme.Mode == UiThemeMode.System &&
                    UiTheme.RefreshSystemTheme())
                {
                    UiTheme.ApplyToAllOpenForms();
                }
                QueueScaleRefresh(true);
            }
        }

        private bool ShouldPlayCloseFade(FormClosingEventArgs e)
        {
            return UseNativeOpenTransition && UiMotion.Enabled &&
                windowShown && Visible && Opacity > 0.05 &&
                WindowState != FormWindowState.Minimized &&
                !TrayHost.Background && !TrayHost.Exiting &&
                e.CloseReason == CloseReason.UserClosing &&
                Bounds.Right > -1000 && Bounds.Bottom > -1000;
        }

        private bool TryBeginCloseFade()
        {
            pendingCloseResult = DialogResult != DialogResult.None
                ? DialogResult
                : (Modal ? DialogResult.Cancel : DialogResult.None);
            UiMotion.DisableWindowTransitions(Handle);
            if (!UiMotion.EnableLayeredAlpha(Handle, 255, true))
            {
                return false;
            }
            closeFadeLayered = true;
            closingFadeActive = true;
            UiMotion.Animate(this, "form-close-fade", 1f, 0f, UiMotion.DialogCloseFadeMs,
                delegate(float amount)
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    byte alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(255f * amount)));
                    UiMotion.SetWindowAlpha(Handle, alpha);
                    if (amount <= 0.001f)
                    {
                        UiMotion.SetWindowAlpha(Handle, 0);
                        closingFadeActive = false;
                        closingFadeDone = true;
                        if (!IsDisposed)
                        {
                            if (Modal)
                            {
                                DialogResult = pendingCloseResult != DialogResult.None
                                    ? pendingCloseResult
                                    : DialogResult.Cancel;
                            }
                            else
                            {
                                Close();
                            }
                        }
                    }
                }, UiMotionCurve.Windows11Exit, true);
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (closingFadeDone)
            {
                return;
            }
            if (closingFadeActive)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    return;
                }
                UiMotion.Stop(this, "form-close-fade");
                closingFadeActive = false;
                closingFadeDone = true;
                return;
            }
            if (TrayHost.HandleClosing(this, e))
            {
                e.Cancel = true;
                return;
            }
            CancelUiZoomAnimation();
            UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            base.OnFormClosing(e);
            if (e.Cancel || !IsHandleCreated)
            {
                return;
            }
            UiMotion.DisableWindowTransitions(Handle);
            if (ShouldPlayCloseFade(e) && TryBeginCloseFade())
            {
                e.Cancel = true;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            TrayHost.Closed(this);
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UiMotion.Stop(this, "form-close-fade");
                CancelUiZoomAnimation();
                UiMotion.ClearCloakIfNeeded(this, ref cloakedForFirstFrame);
            }
            base.Dispose(disposing);
            if (disposing)
            {
                DisposeFonts(fonts);
            }
        }

        private static void DisposeFonts(Dictionary<Font, Font> cachedFonts)
        {
            foreach (Font font in cachedFonts.Values)
            {
                font.Dispose();
            }
            cachedFonts.Clear();
        }

        private static int Pixels(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private sealed class ControlLayout
        {
            internal readonly Control Control;
            private readonly Rectangle bounds;
            private readonly Padding margin;
            private readonly Font font;
            private readonly int radius;

            internal ControlLayout(Control control, Font font)
            {
                Control = control;
                bounds = control.Bounds;
                margin = control.Margin;
                this.font = font;
                var card = control as CardPanel;
                radius = card == null ? 0 : card.Radius;
            }

            internal void Apply(ScaledForm form, float scale)
            {
                if (font != null)
                {
                    Control.Font = form.ScaledFont(font);
                }
                Control.Margin = new Padding(Pixels(margin.Left, scale), Pixels(margin.Top, scale),
                    Pixels(margin.Right, scale), Pixels(margin.Bottom, scale));
                var card = Control as CardPanel;
                if (card != null)
                {
                    card.Radius = Math.Max(1, Pixels(radius, scale));
                }
                if (Control.Dock == DockStyle.Top || Control.Dock == DockStyle.Bottom)
                {
                    Control.Height = Pixels(bounds.Height, scale);
                }
                else if (Control.Dock == DockStyle.None)
                {
                    Control.SetBounds(Pixels(bounds.Left, scale), Pixels(bounds.Top, scale),
                        Pixels(bounds.Width, scale), Pixels(bounds.Height, scale));
                }
                var input = Control as SetupInput;
                if (input != null)
                {
                    input.RefreshLayout();
                }
            }
        }
    }
}
