using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// B3-IV in-window page base. Existing dialog content classes keep their
    /// layout/business code while living inside the single ControlForm host.
    /// The compatibility surface mirrors the small Form API slice used by the
    /// old dialogs; standalone tests can still show a page in a temporary
    /// modal/scaled host window.
    /// </summary>
    internal class B3PageControl : UserControl
    {
        private struct LayoutEntry
        {
            internal Control Control;
            internal Rectangle Bounds;
            internal Padding Margin;
            internal Font Font;
            internal int Radius;
        }

        private bool keyPreview;
        private IButtonControl acceptButton;
        private IButtonControl cancelButton;
        private DialogResult dialogResult;
        private bool loadingRaised;
        private bool shownRaised;
        private bool closeCompleted;
        private bool modalHosted;
        private ControlForm windowHost;
        private PageDialogForm standaloneHost;
        private bool standaloneClosing;
        private bool layoutCaptured;
        private Size designSize;
        private Font designFont;
        private readonly List<LayoutEntry> layouts = new List<LayoutEntry>();
        private Dictionary<Font, Font> fonts = new Dictionary<Font, Font>();
        private float effectiveScale = 1f;
        private bool hostScaleApplied;

        public B3PageControl()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint, true);
            DoubleBuffered = true;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            B3Backdrop.PaintSurface(e.Graphics, this, DashboardPalette.WorkspaceBack);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiTheme.ApplyNativeScrollbarTheme(this);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) UiTheme.ApplyNativeScrollbarTheme(this);
        }

        public event EventHandler Shown;
        public event FormClosingEventHandler FormClosing;
        public event FormClosedEventHandler FormClosed;
        public event EventHandler Activated;

        // ---- Form API compatibility surface ----
        public FormBorderStyle FormBorderStyle { get; set; }
        public FormStartPosition StartPosition { get; set; }
        public bool MaximizeBox { get; set; }
        public bool MinimizeBox { get; set; }
        public bool ShowInTaskbar { get; set; }
        public double Opacity { get; set; }
        public new AutoScaleMode AutoScaleMode { get; set; }
        public Icon Icon { get; set; }
        public IWin32Window Owner { get; set; }
        public IButtonControl AcceptButton
        {
            get { return acceptButton; }
            set { acceptButton = value; }
        }
        public IButtonControl CancelButton
        {
            get { return cancelButton; }
            set { cancelButton = value; }
        }
        public bool KeyPreview
        {
            get { return keyPreview; }
            set { keyPreview = value; }
        }
        public DialogResult DialogResult
        {
            get { return dialogResult; }
            set { dialogResult = value; }
        }
        public FormWindowState WindowState
        {
            get { return standaloneHost != null ? standaloneHost.WindowState : FormWindowState.Normal; }
            set
            {
                if (standaloneHost != null && !standaloneHost.IsDisposed)
                    standaloneHost.WindowState = value;
            }
        }
        public bool Modal
        {
            get { return modalHosted || standaloneHost != null; }
        }
        public bool IsClosingFadeActive { get { return false; } }
        public bool HasBeenShown { get { return shownRaised; } }
        public bool IsHostedInWindow { get { return windowHost != null; } }
        public bool IsModalHosted { get { return modalHosted; } }
        internal static ModelLibraryForm FindStandaloneModelLibrary(Form host)
        {
            if (host == null) return null;
            foreach (Control child in host.Controls)
            {
                var library = child as ModelLibraryForm;
                if (library != null) return library;
            }
            return null;
        }
        internal ControlForm WindowHost { get { return windowHost; } }
        internal Form StandaloneHostForm
        {
            get { return standaloneHost != null && !standaloneHost.IsDisposed ? standaloneHost : null; }
        }
        internal Form OwnerForm
        {
            get
            {
                Form f = Owner as Form;
                if (f != null) return f;
                Control c = Owner as Control;
                if (c != null) return c.FindForm();
                return null;
            }
        }
        internal void ApplyWindowTheme(bool active) { }
        internal void RefreshUiScale()
        {
            if (windowHost != null && !windowHost.IsDisposed)
                ApplyHostScale(windowHost.EffectiveScale);
            else
            {
                Invalidate(true);
                OnUiScaleApplied();
            }
        }
        internal float EffectiveScale { get { return effectiveScale; } }
        internal Size CurrentLogicalDesignSize { get { return designSize; } }
        protected internal bool AllowCloseToTray { get { return true; } }
        protected internal float UiZoomFactor { get { return UiZoom.Factor; } }
        protected virtual bool EnableDarkAmberGlow { get { return true; } }
        protected virtual Size MinimumDesignSize { get { return designSize; } }
        protected virtual bool UseNativeOpenTransition { get { return false; } }
        protected virtual Color WindowCaptionBackColor { get { return DashboardPalette.WorkspaceBack; } }
        protected virtual Color WindowCaptionTextColor { get { return DashboardPalette.Ink; } }
        protected virtual Color WindowCaptionBorderColor { get { return DashboardPalette.Line; } }
        internal string TrayStatus;

        protected void UpdateDesignHeight(int logicalHeight)
        {
            if (logicalHeight <= 0) return;
            if (designFont == null)
            {
                ClientSize = new Size(ClientSize.Width, logicalHeight);
                return;
            }
            designSize = new Size(designSize.Width, logicalHeight);
        }

        public new void Show()
        {
            Show(null);
        }

        public void Show(IWin32Window owner)
        {
            ControlForm host = ResolveHost(owner);
            if (host != null && host.CanHostPages)
            {
                host.OpenModallessPageFromPage(this);
                return;
            }
            ShowStandalone(owner, false);
        }

        public void Activate()
        {
            if (!IsDisposed && CanSelect) Select();
        }

        public new void Select()
        {
            base.Select();
        }

        public DialogResult ShowDialog()
        {
            return ShowDialog(null);
        }

        public DialogResult ShowDialog(IWin32Window owner)
        {
            Owner = owner;
            ControlForm host = ResolveHost(owner);
            if (host != null && host.CanHostPages)
            {
                return host.RunModalPage(this);
            }
            return ShowStandaloneDialog(owner);
        }

        public void Close()
        {
            if (IsDisposed) return;
            if (windowHost != null)
            {
                CloseRequestedFromShell();
                return;
            }
            if (standaloneHost != null)
            {
                if (CloseRequestedByShell())
                {
                    standaloneClosing = true;
                    try
                    {
                        if (standaloneHost.DialogResult == DialogResult.None)
                        { standaloneHost.DialogResult = dialogResult; }
                        standaloneHost.Close();
                    }
                    finally { standaloneClosing = false; }
                }
                return;
            }
            // Detached page: still run the closing events so timers can stop.
            if (CloseRequestedByShell())
            {
                standaloneClosing = true;
                try { Visible = false; }
                finally { standaloneClosing = false; }
            }
        }

        private bool CloseRequestedByShell()
        {
            if (closeCompleted) return true;
            var args = new FormClosingEventArgs(CloseReason.UserClosing, false);
            OnFormClosing(args);
            if (args.Cancel) return false;
            closeCompleted = true;
            OnFormClosed(new FormClosedEventArgs(CloseReason.UserClosing));
            return true;
        }

        internal virtual bool CanLeavePage()
        {
            return true;
        }

        internal bool CloseRequestedFromShell()
        {
            if (IsDisposed) return false;
            if (!CloseRequestedByShell()) return false;
            if (windowHost != null) windowHost.CloseHostedPageFromPage(this);
            return true;
        }

        internal bool RequestBackFromShell()
        {
            if (IsDisposed) return false;
            if (Modal && dialogResult == DialogResult.None) dialogResult = DialogResult.Cancel;
            return CloseRequestedFromShell();
        }

        internal bool CloseFromShellBack()
        {
            return RequestBackFromShell();
        }

        internal ControlForm ResolveHost(IWin32Window owner)
        {
            var direct = owner as ControlForm;
            if (direct != null && !direct.IsDisposed) return direct;
            var ownerControl = owner as Control;
            if (ownerControl != null)
            {
                ControlForm h = FindControlForm(ownerControl);
                if (h != null) return h;
            }
            Control parent = Parent;
            while (parent != null)
            {
                var form = parent as ControlForm;
                if (form != null && !form.IsDisposed) return form;
                parent = parent.Parent;
            }
            if (windowHost != null && !windowHost.IsDisposed) return windowHost;
            return null;
        }

        private static ControlForm FindControlForm(Control control)
        {
            Control current = control;
            while (current != null)
            {
                var form = current as ControlForm;
                if (form != null && !form.IsDisposed) return form;
                Control next = current.Parent;
                if (next == null && current is Form)
                {
                    next = ((Form)current).Owner;
                }
                current = next;
            }
            return null;
        }

        internal void AttachToHost(ControlForm host, bool modal)
        {
            windowHost = host;
            modalHosted = modal;
            standaloneHost = null;
            PrepareForHosting();
            CaptureDesignLayout();
            ApplyHostScale(host != null ? host.EffectiveScale : 1f);
            ApplyPageTheme();
        }

        internal void DetachFromHost()
        {
            windowHost = null;
            modalHosted = false;
        }

        private void PrepareForHosting()
        {
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            Visible = true;
        }

        private void CaptureDesignLayout()
        {
            if (layoutCaptured) return;
            layoutCaptured = true;
            designSize = ClientSize;
            designFont = Font;
            layouts.Clear();
            CaptureLayout(this, designFont);
        }

        private void CaptureLayout(Control parent, Font parentFont)
        {
            foreach (Control child in parent.Controls)
            {
                Font ownFont = null;
                try
                {
                    if (child.Font != null && !child.Font.Equals(parentFont)) ownFont = child.Font;
                }
                catch { }
                var card = child as CardPanel;
                layouts.Add(new LayoutEntry
                {
                    Control = child,
                    Bounds = child.Bounds,
                    Margin = child.Margin,
                    Font = ownFont,
                    Radius = card == null ? 0 : card.Radius
                });
                if (!(child is SetupInput) && !(child is CloudflareTunnelPage)) CaptureLayout(child, child.Font ?? parentFont);
            }
        }

        internal void ApplyHostScale(float scale)
        {
            if (scale <= 0.05f || float.IsNaN(scale) || float.IsInfinity(scale)) scale = 1f;
            if (!layoutCaptured) CaptureDesignLayout();
            if (hostScaleApplied && Math.Abs(effectiveScale - scale) < 0.0001f) return;
            var previousFonts = fonts;
            fonts = new Dictionary<Font, Font>();
            effectiveScale = scale;
            SuspendLayout();
            foreach (LayoutEntry entry in layouts)
            {
                if (entry.Control != null && !entry.Control.IsDisposed) entry.Control.SuspendLayout();
            }
            try
            {
                if (designFont != null) Font = ScaledFont(designFont);
                MinimumSize = Size.Empty;
                MaximumSize = Size.Empty;
                foreach (LayoutEntry entry in layouts)
                {
                    Control control = entry.Control;
                    if (control == null || control.IsDisposed) continue;
                    if (entry.Font != null) control.Font = ScaledFont(entry.Font);
                    control.Margin = new Padding(Px(entry.Margin.Left, scale), Px(entry.Margin.Top, scale),
                        Px(entry.Margin.Right, scale), Px(entry.Margin.Bottom, scale));
                    var card = control as CardPanel;
                    if (card != null) card.Radius = Math.Max(1, Px(entry.Radius, scale));
                    if (control.Dock == DockStyle.Top || control.Dock == DockStyle.Bottom)
                    {
                        control.Height = Px(entry.Bounds.Height, scale);
                    }
                    else if (control.Dock == DockStyle.None)
                    {
                        control.SetBounds(Px(entry.Bounds.Left, scale), Px(entry.Bounds.Top, scale),
                            Px(entry.Bounds.Width, scale), Px(entry.Bounds.Height, scale));
                    }
                    var input = control as SetupInput;
                    if (input != null) input.RefreshLayout();
                }
            }
            finally
            {
                for (int i = layouts.Count - 1; i >= 0; i--)
                {
                    Control c = layouts[i].Control;
                    if (c != null && !c.IsDisposed) c.ResumeLayout(true);
                }
                ResumeLayout(true);
                DisposeFontsNotInUse(previousFonts);
            }
            hostScaleApplied = true;
            Invalidate(true);
            OnUiScaleApplied();
            ArrangeWorkspace();
        }

        private void DisposeFontsNotInUse(Dictionary<Font, Font> previousFonts)
        {
            if (previousFonts == null || previousFonts.Count == 0) return;
            var kept = new Dictionary<Font, Font>();
            foreach (KeyValuePair<Font, Font> pair in previousFonts)
            {
                Font old = pair.Value;
                if (old == null) continue;
                // WinForms skips a Font assignment when the new instance is
                // value-equal to the current one. A control can therefore
                // still reference the previous instance after a same-size
                // rescale; disposing it would leave the whole page with an
                // invalid native font. Keep those instances alive and only
                // release fonts that are truly no longer in use.
                bool referenced = ReferenceEquals(Font, old);
                for (int i = 0; !referenced && i < layouts.Count; i++)
                {
                    Control c = layouts[i].Control;
                    if (c != null && !c.IsDisposed && ReferenceEquals(c.Font, old))
                        referenced = true;
                }
                for (int i = 0; !referenced && i < layouts.Count; i++)
                {
                    Control c = layouts[i].Control;
                    if (c == null || c.IsDisposed) continue;
                    for (int j = 0; j < c.Controls.Count; j++)
                    {
                        if (ReferenceEquals(c.Controls[j].Font, old))
                        {
                            referenced = true;
                            break;
                        }
                    }
                }
                if (referenced)
                {
                    kept.Add(pair.Key, old);
                    continue;
                }
                bool duplicated = false;
                foreach (Font current in fonts.Values)
                {
                    if (ReferenceEquals(current, old) || (current != null && current.Equals(old)))
                    {
                        duplicated = true;
                        break;
                    }
                }
                if (duplicated)
                {
                    kept.Add(pair.Key, old);
                    continue;
                }
                try { old.Dispose(); } catch { }
            }
            if (kept.Count > 0)
            {
                // Retain only keys that are not already present in the active
                // cache; active keys must map to the freshly scaled font.
                foreach (KeyValuePair<Font, Font> pair in kept)
                {
                    if (!fonts.ContainsKey(pair.Key)) fonts.Add(pair.Key, pair.Value);
                }
            }
        }

        internal Font ScaledFont(Font source)
        {
            if (source == null) return null;
            if (designFont == null) return source;
            Font result;
            if (!fonts.TryGetValue(source, out result))
            {
                // Legacy dialog captions below 8.25pt become hard to read on a full page.
                float points = IsHostedInWindow ? Math.Max(8.25f, source.SizeInPoints) : source.SizeInPoints;
                result = UiScale.CreateFont(source.Name, points, source.Style, effectiveScale);
                fonts.Add(source, result);
            }
            return result;
        }

        internal void ApplyPageTheme()
        {
            try
            {
                var themed = this as IB3ThemedForm;
                if (themed != null)
                {
                    UiPaint.Suspend(this);
                    try
                    {
                        themed.ApplyB3Theme();
                        Invalidate(true);
                    }
                    finally { UiPaint.Resume(this); }
                    return;
                }
                UiTheme.ApplyToPageControl(this);
            }
            catch
            {
            }
        }

        private static int Px(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private static int Px(float value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        internal void RaiseLoad()
        {
            if (loadingRaised) return;
            loadingRaised = true;
            OnLoad(EventArgs.Empty);
        }

        internal void RaiseShown()
        {
            if (shownRaised) return;
            shownRaised = true;
            OnShown(EventArgs.Empty);
        }

        internal void RaisePageActivated()
        {
            OnActivated(EventArgs.Empty);
            OnPageShownAgain();
        }

        protected virtual void OnPageShownAgain()
        {
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
        }

        protected virtual void OnShown(EventArgs e)
        {
            EventHandler handler = Shown;
            if (handler != null) handler(this, e);
        }

        protected virtual void OnActivated(EventArgs e)
        {
            EventHandler handler = Activated;
            if (handler != null) handler(this, e);
        }

        protected virtual void OnFormClosing(FormClosingEventArgs e)
        {
            FormClosingEventHandler handler = FormClosing;
            if (handler != null) handler(this, e);
        }

        protected virtual void OnFormClosed(FormClosedEventArgs e)
        {
            FormClosedEventHandler handler = FormClosed;
            if (handler != null) handler(this, e);
        }

        // Only embedded pages use these logical coordinates. Always derive a new
        // frame from the original bounds, never from the previous DPI pass.
        protected Action<int, int> WorkspaceLayout;
        private bool arrangingWorkspace;

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ArrangeWorkspace();
        }

        private void ArrangeWorkspace()
        {
            if (!IsHostedInWindow || WorkspaceLayout == null || arrangingWorkspace ||
                ClientSize.Width < 1 || ClientSize.Height < 1 || IsDisposed) return;
            arrangingWorkspace = true;
            SuspendLayout();
            try
            {
                WorkspaceLayout((int)(ClientSize.Width / EffectiveScale),
                    (int)(ClientSize.Height / EffectiveScale));
            }
            finally
            {
                ResumeLayout(true);
                arrangingWorkspace = false;
            }
        }

        protected Rectangle OriginalBounds(Control child)
        {
            foreach (LayoutEntry item in layouts)
                if (item.Control == child) return item.Bounds;
            return Rectangle.Empty;
        }

        protected void PlaceInPage(Control c, int x, int y, int w, int h)
        {
            float scale = EffectiveScale;
            c.SetBounds(Px(x, scale), Px(y, scale), Px(Math.Max(1, w), scale), Px(Math.Max(1, h), scale));
        }

        protected virtual void OnUiScaleApplied()
        {
        }

        internal bool HandleStandaloneClosing(CloseReason reason, ref bool cancel)
        {
            if (standaloneClosing || closeCompleted) return true;
            var args = new FormClosingEventArgs(reason, false);
            OnFormClosing(args);
            if (args.Cancel)
            {
                cancel = true;
                return false;
            }
            closeCompleted = true;
            return true;
        }

        internal void RaiseStandaloneClosed(CloseReason reason)
        {
            if (!closeCompleted)
            {
                closeCompleted = true;
            }
            OnFormClosed(new FormClosedEventArgs(reason));
        }

        private static bool ButtonIsEnabled(IButtonControl button)
        {
            Control c = button as Control;
            return c != null && c.Enabled;
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (ButtonIsEnabled(cancelButton))
                {
                    cancelButton.PerformClick();
                    return true;
                }
                if (windowHost != null)
                {
                    if (windowHost.RequestPageBack(this)) return true;
                }
                else if (Modal || Parent == null)
                {
                    RequestBackFromShell();
                    return true;
                }
            }
            else if (keyData == Keys.Enter)
            {
                if (ButtonIsEnabled(acceptButton) && !(ActiveControl is TextBoxBase && ((TextBoxBase)ActiveControl).Multiline))
                {
                    acceptButton.PerformClick();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ShowStandalone(IWin32Window owner, bool modal)
        {
            CaptureDesignLayout();
            ApplyHostScale(1f);
            var host = new PageDialogForm(this);
            standaloneHost = host;
            Owner = owner;
            if (modal)
            {
                DialogResult result = host.ShowDialog(owner);
                if (dialogResult == DialogResult.None)
                {
                    dialogResult = result;
                }
            }
            else host.Show(owner);
        }

        private DialogResult ShowStandaloneDialog(IWin32Window owner)
        {
            ShowStandalone(owner, true);
            return dialogResult;
        }

        // Always opens as an independent modal window instead of a hosted
        // in-window page. Used for pickers that should feel like a popup
        // over the current page rather than a navigation destination.
        internal DialogResult ShowModalWindow(IWin32Window owner)
        {
            return ShowStandaloneDialog(owner);
        }

        internal void DetachStandaloneHost()
        {
            standaloneHost = null;
            if (windowHost == null) closeCompleted = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeFonts(fonts);
                fonts.Clear();
            }
            base.Dispose(disposing);
        }

        private static void DisposeFonts(Dictionary<Font, Font> cache)
        {
            if (cache == null) return;
            foreach (Font font in cache.Values)
            {
                try { font.Dispose(); } catch { }
            }
        }

        private sealed class PageDialogForm : ScaledForm
        {
            private readonly B3PageControl page;

            internal PageDialogForm(B3PageControl page)
            {
                this.page = page;
                Text = page.Text ?? "Basalt";
                ClientSize = page.ClientSize;
                if (ClientSize.Width < 320) ClientSize = new Size(720, 520);
                StartPosition = page.StartPosition;
                FormBorderStyle = page.FormBorderStyle;
                MaximizeBox = page.MaximizeBox;
                MinimizeBox = page.MinimizeBox;
                ShowInTaskbar = page.ShowInTaskbar;
                BackColor = DashboardPalette.WorkspaceBack;
                ForeColor = DashboardPalette.Ink;
                Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
                AutoScaleMode = AutoScaleMode.None;
                if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;
                page.Dock = DockStyle.Fill;
                Controls.Add(page);
                FormClosing += delegate(object sender, FormClosingEventArgs e)
                {
                    bool cancel = false;
                    page.HandleStandaloneClosing(e.CloseReason, ref cancel);
                    if (cancel) e.Cancel = true;
                };
                FormClosed += delegate(object sender, FormClosedEventArgs e)
                {
                    page.RaiseStandaloneClosed(e.CloseReason);
                    page.DetachStandaloneHost();
                };
            }

            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                page.RaiseLoad();
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                page.RaiseShown();
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                // The standalone library behaves like the old modeless tool
                // window: a modal sibling (compact notice, etc.) must not leave
                // it disabled behind the dialog.
                if (m.Msg == 0x000A && m.WParam == IntPtr.Zero && IsHandleCreated)
                {
                    var library = page as ModelLibraryForm;
                    if (library != null)
                    {
                        try { BeginInvoke(new Action(library.EnsureEnabled)); }
                        catch (InvalidOperationException) { }
                    }
                }
            }
        }
    }
}