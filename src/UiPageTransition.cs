using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// A double-buffered container used for page hosts and page surfaces.
    /// Keeping the host itself buffered prevents intermediate child layouts
    /// from reaching the screen while a page swap is being prepared.
    /// </summary>
    internal sealed class UiBufferedPanel : Panel
    {
        internal UiBufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw, true);
            Margin = new Padding(0);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Control parent = Parent;
            if (BackColor.A == 0 && parent != null)
            {
                // Transparent hosts let the page's real backdrop (including the
                // amber glow) continue behind rows and fields instead of
                // cutting a flat, darker rectangle into it.
                GraphicsState state = e.Graphics.Save();
                try
                {
                    e.Graphics.TranslateTransform(-Left, -Top);
                    Rectangle clip = e.ClipRectangle;
                    Rectangle client = new Rectangle(0, 0, Width, Height);
                    if (clip.Width <= 0 || clip.Height <= 0) clip = client;
                    clip.Intersect(client);
                    clip.Offset(Left, Top);
                    using (var pe = new PaintEventArgs(e.Graphics, clip))
                    {
                        InvokePaintBackground(parent, pe);
                        InvokePaint(parent, pe);
                    }
                }
                finally
                {
                    e.Graphics.Restore(state);
                }
                return;
            }
            base.OnPaintBackground(e);
        }
    }

    /// <summary>
    /// Presents a page change as a single Windows 11 Fluent entrance: the
    /// complete new page snapshot rises a few pixels while fading in over the
    /// page background with a quadratic ease-out. The old page is
    /// never drawn underneath, so there is no cross-fade ghost; there is no
    /// horizontal travel; and because the new snapshot enters immediately
    /// there is no empty flash between two pages.
    /// </summary>
    internal sealed class UiPageTransitionOverlay : Control
    {
        private const float InitialProgress = 0f;
        internal const float EntranceOffset = 9f;
        private const int WmNcHitTest = 0x0084;
        private const int HtTransparent = -1;

        private readonly Bitmap oldFrame;
        private readonly Bitmap frame;
        private readonly Color background;
        private readonly float entranceOffset;
        private readonly int cornerRadius;
        private float progress = InitialProgress;

        internal UiPageTransitionOverlay(Bitmap frame, Color background,
            float entranceOffset = EntranceOffset, int cornerRadius = 0, Bitmap oldFrame = null)
        {
            this.oldFrame = oldFrame;
            this.frame = frame;
            this.background = background;
            this.entranceOffset = entranceOffset;
            this.cornerRadius = Math.Max(0, cornerRadius);
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Opaque |
                     ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Cursor = Cursors.Default;
            BackColor = background;
        }

        internal void SetProgress(float value)
        {
            progress = UiMotion.Clamp01(value);
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            // The snapshot is purely visual. Let mouse, hover and wheel input
            // go straight through to the live page underneath instead of
            // swallowing interaction for the duration of the fade.
            if (m.Msg == WmNcHitTest)
            {
                m.Result = (IntPtr)HtTransparent;
                return;
            }
            base.WndProc(ref m);
        }

        private static void DrawWithAlpha(Graphics graphics, Bitmap bmp, float x, float y,
            int width, int height, float alpha)
        {
            if (bmp == null || alpha <= 0.005f) return;
            if (alpha >= 0.995f)
            {
                graphics.DrawImage(bmp, new RectangleF(x, y, width, height));
                return;
            }
            var cm = new ColorMatrix { Matrix33 = Math.Max(0f, Math.Min(1f, alpha)) };
            using (var attrs = new ImageAttributes())
            {
                attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                PointF[] dest = new[]
                {
                    new PointF(x, y),
                    new PointF(x + width, y),
                    new PointF(x, y + height)
                };
                graphics.DrawImage(bmp, dest, new RectangleF(0f, 0f, bmp.Width, bmp.Height),
                    GraphicsUnit.Pixel, attrs);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.SmoothingMode = SmoothingMode.None;

            int width = Math.Max(1, ClientSize.Width);
            int height = Math.Max(1, ClientSize.Height);
            if (frame == null) return;
            GraphicsState state = null;
            if (cornerRadius > 0)
            {
                state = graphics.Save();
                using (var outline = CardPanel.RoundRect(
                    new Rectangle(0, 0, Math.Max(1, width - 1), Math.Max(1, height - 1)), cornerRadius))
                {
                    graphics.SetClip(outline, CombineMode.Intersect);
                }
            }
            try
            {
                float remaining = 1f - progress;
                float enterOffset = entranceOffset * remaining;

                if (oldFrame != null)
                {
                    // True dual-snapshot cross-fade preserves dark-mode radial backdrop glows
                    // continuously without flattening them under a solid color veil.
                    B3Backdrop.PaintSurface(graphics, this, background);
                    float oldAlpha = UiMotion.Clamp01(1f - progress * 1.35f);
                    float exitOffset = -entranceOffset * 0.45f * UiMotion.Clamp01(progress * 1.25f);
                    DrawWithAlpha(graphics, oldFrame, 0f, exitOffset, width, height, oldAlpha);
                    float newAlpha = UiMotion.Clamp01(progress * 1.15f);
                    DrawWithAlpha(graphics, frame, 0f, enterOffset, width, height, newAlpha);
                }
                else
                {
                    B3Backdrop.PaintSurface(graphics, this, background);
                    float newAlpha = 0.28f + 0.72f * progress;
                    DrawWithAlpha(graphics, frame, 0f, enterOffset, width, height, newAlpha);
                }
            }
            finally
            {
                if (state != null) graphics.Restore(state);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (oldFrame != null) oldFrame.Dispose();
                if (frame != null) frame.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Opaque snapshot shown over a window while its in-place UI zoom animates.
    /// The old UI is stretched uniformly to the current client rectangle; no
    /// live controls and no second page are visible underneath, so the zoom
    /// cannot leave a ghost image or flash an intermediate layout.
    /// </summary>
    // Informational comment left intentionally short; motion is handled by
    // UiScale.StartUiZoomAnimation.
    internal sealed class UiScaleSnapshotOverlay : Control
    {
        private const int WmNcHitTest = 0x0084;
        private const int HtTransparent = -1;
        private readonly Bitmap frame;
        private readonly Color background;
        private readonly Size fromSize;
        private float progress;

        internal UiScaleSnapshotOverlay(Bitmap frame, Color background, Size fromSize)
        {
            this.frame = frame;
            this.background = background;
            this.fromSize = fromSize;
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Opaque |
                     ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Cursor = Cursors.Default;
            BackColor = background;
        }

        internal void SetProgress(float value)
        {
            progress = UiMotion.Clamp01(value);
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmNcHitTest)
            {
                m.Result = (IntPtr)HtTransparent;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.None;
            int width = Math.Max(1, ClientSize.Width);
            int height = Math.Max(1, ClientSize.Height);
            using (var backdrop = new SolidBrush(background))
            {
                graphics.FillRectangle(backdrop, 0, 0, width, height);
            }
            if (frame == null || frame.Width <= 0 || frame.Height <= 0)
            {
                return;
            }

            float eased = UiMotion.Clamp01(progress);
            int fromW = Math.Max(1, fromSize.Width);
            int fromH = Math.Max(1, fromSize.Height);
            int drawW = Math.Max(1, (int)Math.Round(fromW + (width - fromW) * eased));
            int drawH = Math.Max(1, (int)Math.Round(fromH + (height - fromH) * eased));
            int x = (width - drawW) / 2;
            int y = (height - drawH) / 2;
            if (drawW == width && drawH == height)
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImageUnscaled(frame, 0, 0);
                return;
            }
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(frame, new Rectangle(x, y, drawW, drawH),
                    0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && frame != null)
            {
                frame.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Coordinates interruption-safe page switches. The caller keeps the
    /// target page's controls laid out before invoking Switch, and wraps the
    /// change in UiPaint.Suspend/Resume so no intermediate frame is shown.
    /// </summary>
    internal static class UiPageTransition
    {
        private sealed class ActiveState
        {
            internal Control Host;
            internal Control Surface;
            internal UiPageTransitionOverlay Overlay;
            internal EventHandler DisposedHandler;
        }

        private static readonly Dictionary<Control, ActiveState> Active =
            new Dictionary<Control, ActiveState>();

        internal static bool IsRunning(Control host)
        {
            return host != null && Active.ContainsKey(host);
        }

        internal static void Finish(Control host)
        {
            if (host == null)
            {
                return;
            }
            ActiveState state;
            if (!Active.TryGetValue(host, out state))
            {
                return;
            }
            Active.Remove(host);
            if (state.DisposedHandler != null)
            {
                try { host.Disposed -= state.DisposedHandler; }
                catch { }
            }
            try
            {
                if (state.Overlay != null && !state.Overlay.IsDisposed)
                {
                    UiMotion.Stop(state.Overlay, "page-entrance");
                    Control parent = state.Overlay.Parent;
                    if (parent != null)
                    {
                        parent.Controls.Remove(state.Overlay);
                    }
                    state.Overlay.Dispose();
                }
            }
            catch
            {
            }
            try
            {
                Control target = (state.Surface != null && !state.Surface.IsDisposed) ? state.Surface : host;
                if (target != null && !target.IsDisposed)
                {
                    target.Invalidate(true);
                    if (target.IsHandleCreated && target.Visible) target.Update();
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// Applies a page state change atomically and, when the owning surface
        /// is already visible, presents the new complete snapshot through a
        /// single Windows 11 entrance animation. All controls have laid out
        /// before the snapshot is captured, so nothing inside the page can
        /// finish loading earlier than the rest of the page.
        /// </summary>
        internal static bool TransitionSurface(Control host, Action apply,
            int duration, bool animate)
        {
            return TransitionSurface(host, host, apply, duration, animate);
        }

        /// <summary>
        /// Same as TransitionSurface, but only snapshots and overlays the
        /// supplied content surface (for example the page host) so static
        /// chrome such as window titles and tabs never fades or shifts.
        /// </summary>
        internal static bool TransitionSurface(Control host, Control surface, Action apply,
            int duration, bool animate)
        {
            if (host == null || apply == null)
            {
                return false;
            }
            if (surface == null || surface.IsDisposed)
            {
                surface = host;
            }
            Size size = surface.ClientSize;
            bool canAnimate = animate && UiMotion.Enabled && duration > 0 &&
                host.IsHandleCreated && host.Visible && size.Width > 0 && size.Height > 0;

            Bitmap oldFrame = null;
            if (canAnimate)
            {
                oldFrame = CaptureSurface(surface);
            }
            Finish(host);

            bool started = false;
            Bitmap newFrame = null;
            ActiveState state = null;
            UiPaint.Suspend(host);
            try
            {
                host.SuspendLayout();
                try
                {
                    apply();
                }
                finally
                {
                    host.ResumeLayout(true);
                }
                if (surface != host) surface.PerformLayout();
                if (canAnimate)
                {
                    newFrame = CaptureSurface(surface);
                }
                if (newFrame != null)
                {
                    state = AttachOverlay(host, surface, newFrame, oldFrame);
                    newFrame = null;
                    oldFrame = null;
                    started = true;
                }
            }
            finally
            {
                if (oldFrame != null)
                {
                    oldFrame.Dispose();
                }
                if (newFrame != null)
                {
                    newFrame.Dispose();
                }
                UiPaint.Resume(host);
            }
            if (state != null)
            {
                StartOverlayAnimation(state, duration);
            }
            return started;
        }

        /// <summary>
        /// Plays a short entrance for a container whose contents were already
        /// updated in place. Used for occasional state swaps such as the setup
        /// wizard's inline progress area.
        /// </summary>
        internal static bool PlayEntrance(Control host, Control surface, int duration)
        {
            if (host == null || surface == null || host.IsDisposed || surface.IsDisposed)
            {
                return false;
            }
            Finish(host);
            Size size = surface.ClientSize;
            if (!UiMotion.Enabled || duration <= 0 || !host.IsHandleCreated ||
                !host.Visible || !surface.Visible || size.Width <= 0 || size.Height <= 0)
            {
                return false;
            }
            Bitmap frame = null;
            ActiveState state = null;
            try
            {
                UiPaint.Suspend(host);
                try
                {
                    host.PerformLayout();
                    surface.PerformLayout();
                    frame = CaptureSurface(surface);
                    if (frame != null)
                    {
                        state = AttachOverlay(host, surface, frame, null);
                        frame = null;
                    }
                }
                finally
                {
                    if (frame != null) frame.Dispose();
                    UiPaint.Resume(host);
                }
                if (state != null)
                {
                    StartOverlayAnimation(state, duration);
                    return true;
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        private static Color ResolveOverlayBackground(Control host, Control surface)
        {
            if (surface is CardPanel && host != null)
            {
                return host.BackColor;
            }
            Color back = surface != null ? surface.BackColor : Color.Empty;
            if (back.A == 255)
            {
                return back;
            }
            return host != null ? host.BackColor : back;
        }

        private static ActiveState AttachOverlay(Control host, Control surface, Bitmap frame, Bitmap oldFrame)
        {
            int width = Math.Max(1, surface.ClientSize.Width);
            int height = Math.Max(1, surface.ClientSize.Height);
            Color background = ResolveOverlayBackground(host, surface);
            float offset = Math.Max(4f, Math.Min(16f,
                UiPageTransitionOverlay.EntranceOffset * UiScale.For(surface)));
            int radius = surface is CardPanel ? ((CardPanel)surface).Radius : 0;
            var overlay = new UiPageTransitionOverlay(frame, background, offset, radius, oldFrame);
            // Cover the complete content surface instead of letting WinForms
            // dock layout shrink the overlay below any docked children.
            overlay.Dock = DockStyle.None;
            overlay.Bounds = new Rectangle(0, 0, width, height);
            surface.Controls.Add(overlay);
            overlay.Bounds = new Rectangle(0, 0, width, height);
            overlay.Visible = true;
            overlay.BringToFront();

            var state = new ActiveState { Host = host, Surface = surface, Overlay = overlay };
            state.DisposedHandler = delegate
            {
                ActiveState current;
                if (Active.TryGetValue(host, out current) && current == state)
                {
                    Finish(host);
                }
            };
            Active[host] = state;
            try { host.Disposed += state.DisposedHandler; }
            catch { }
            return state;
        }

        private static void StartOverlayAnimation(ActiveState state, int duration)
        {
            if (state == null || state.Host == null || state.Overlay == null ||
                state.Host.IsDisposed || state.Overlay.IsDisposed)
            {
                return;
            }
            // Flush frame 0 synchronously after UiPaint.Resume so the clock
            // starts only once the initial snapshot frame is on screen.
            if (state.Host.IsHandleCreated && state.Host.Visible)
            {
                state.Host.Update();
            }
            Control host = state.Host;
            UiPageTransitionOverlay overlay = state.Overlay;
            UiMotion.Animate(overlay, "page-entrance", 0f, 1f, duration,
                delegate(float amount)
                {
                    if (overlay.IsDisposed)
                    {
                        return;
                    }
                    overlay.SetProgress(amount);
                    if (amount >= 0.999f)
                    {
                        ActiveState current;
                        if (Active.TryGetValue(host, out current) && current.Overlay == overlay)
                        {
                            Finish(host);
                        }
                    }
                }, UiMotionCurve.Windows11Decelerate, true);
        }

        internal static Bitmap CaptureSurface(Control control)
        {
            if (control == null || control.IsDisposed)
            {
                return null;
            }
            Size size = control is Form ? control.ClientSize : control.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return null;
            }
            try
            {
                control.CreateControl();
                if (control is Form)
                {
                    // DrawToBitmap renders the complete control tree through
                    // WM_PRINT immediately, so the new frame is current even
                    // while the live window has painting suspended. It also
                    // includes the non-client frame, which is cropped out here
                    // so the overlay only ever contains client pixels.
                    using (var full = new Bitmap(control.Width, control.Height,
                        PixelFormat.Format32bppPArgb))
                    {
                        control.DrawToBitmap(full,
                            new Rectangle(0, 0, control.Width, control.Height));
                        Point clientOrigin = control.PointToScreen(Point.Empty);
                        int offsetX = Math.Max(0, clientOrigin.X - control.Location.X);
                        int offsetY = Math.Max(0, clientOrigin.Y - control.Location.Y);
                        if (offsetX + size.Width > full.Width) offsetX = Math.Max(0, full.Width - size.Width);
                        if (offsetY + size.Height > full.Height) offsetY = Math.Max(0, full.Height - size.Height);
                        var bitmap = new Bitmap(size.Width, size.Height,
                            PixelFormat.Format32bppPArgb);
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            graphics.CompositingMode = CompositingMode.SourceCopy;
                            graphics.DrawImage(full,
                                new Rectangle(0, 0, size.Width, size.Height),
                                new Rectangle(offsetX, offsetY, size.Width, size.Height),
                                GraphicsUnit.Pixel);
                        }
                        return bitmap;
                    }
                }
                var controlBitmap = new Bitmap(size.Width, size.Height,
                    PixelFormat.Format32bppPArgb);
                control.DrawToBitmap(controlBitmap,
                    new Rectangle(0, 0, size.Width, size.Height));
                return controlBitmap;
            }
            catch
            {
                return null;
            }
        }

        internal static void FinishAll(IEnumerable<Control> hosts)
        {
            if (hosts == null) return;
            var snapshot = new List<Control>();
            foreach (Control host in hosts)
            {
                if (host != null) snapshot.Add(host);
            }
            for (int i = 0; i < snapshot.Count; i++)
            {
                Finish(snapshot[i]);
            }
        }
    }
}