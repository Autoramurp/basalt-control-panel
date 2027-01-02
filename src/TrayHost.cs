using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BasaltLauncher
{
    // One tray icon for the entire UI thread, including nested ShowDialog loops.
    internal sealed class TrayHost : IDisposable
    {
        private static TrayHost instance;
        private readonly Form main;
        private readonly NotifyIcon icon;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly Font menuFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        private readonly List<Form> hidden = new List<Form>();
        private readonly List<Form> minimizedStack = new List<Form>();
        private readonly List<FormWindowState> minimizedStates = new List<FormWindowState>();
        private readonly List<Form> stackOrder = new List<Form>();
        private Form active;
        private bool restoring, hiding, exiting, trayHintShown, minimizingStack, startMinimizedPending;
        private bool mainWasMaximized;
        internal static bool CloseToTray = true;
        internal static bool ClosePreferenceKnown { get; private set; }
        internal static Func<bool> CanPromptCloseChoice;
        internal static Func<TrayServiceAction> ServiceActionProvider;
        internal static bool SuppressNotifications { get; set; }
        internal static readonly int RestoreMessage = RegisterWindowMessage("BasaltControlPanel.Restore.v3");
        internal static readonly int EnableOfflineMessage = RegisterWindowMessage("BasaltControlPanel.EnableOffline.v3");
        internal static Action OfflineSignalHandler;
        internal static bool Background { get { return instance != null && instance.hidden.Count > 0; } }
        internal static bool Exiting { get { return instance != null && instance.exiting; } }

        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetLastActivePopup(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
            int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        internal TrayHost(Form window)
        {
            main = window;
            try
            {
                string saved = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "close_to_tray");
                string prompted = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath,
                    "close_to_tray_prompted");
                CloseToTray = !string.Equals(saved, "0", StringComparison.Ordinal);
                // Older builds wrote close_to_tray without a marker. Treat an
                // existing value as a choice so upgrading does not re-ask.
                ClosePreferenceKnown = saved.Length > 0 ||
                    string.Equals(prompted, "1", StringComparison.Ordinal);
            }
            catch
            {
                CloseToTray = true;
                ClosePreferenceKnown = false;
            }
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            menu.Font = menuFont;
            menu.RenderMode = ToolStripRenderMode.Professional;
            menu.Renderer = new DarkTrayMenuRenderer();
            ApplyMenuTheme();
            icon = new NotifyIcon
            {
                Icon = main.Icon ?? SystemIcons.Application,
                Text = "Basalt",
                ContextMenuStrip = menu,
                // The icon appears only while every window is tucked away.
                // A visible window already has a taskbar button; showing both
                // at once is wrong.
                Visible = false
            };
            var toggle = new ToolStripMenuItem("Basalt");
            toggle.Click += delegate
            {
                if (Background) Restore();
                else HideToTray(null);
            };
            var serviceActionItem = new ToolStripMenuItem("");
            serviceActionItem.Visible = false;
            var secondaryActionItem = new ToolStripMenuItem("");
            secondaryActionItem.Visible = false;
            var serviceActionSep = new ToolStripSeparator();
            serviceActionSep.Visible = false;
            Action pendingServiceAction = null;
            Action pendingSecondaryAction = null;
            serviceActionItem.Click += delegate
            {
                Action act = pendingServiceAction;
                if (act != null)
                {
                    try { act(); } catch { }
                }
            };
            secondaryActionItem.Click += delegate
            {
                Action act = pendingSecondaryAction;
                if (act != null)
                {
                    try { act(); } catch { }
                }
            };
            var closePref = new ToolStripMenuItem("关闭窗口时最小化到托盘");
            closePref.Click += delegate { SetClosePreference(!CloseToTray); };
            var exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { ExitFromTray(); };
            menu.Items.Add(toggle);
            menu.Items.Add(serviceActionSep);
            menu.Items.Add(serviceActionItem);
            menu.Items.Add(secondaryActionItem);
            menu.Items.Add(closePref);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exit);
            menu.Opening += delegate
            {
                ApplyMenuTheme();
                toggle.Text = Background
                    ? UiLanguage.T("显示窗口", "Show window")
                    : UiLanguage.T("隐藏到托盘", "Hide to tray");
                TrayServiceAction svcAct = null;
                try { if (ServiceActionProvider != null) svcAct = ServiceActionProvider(); }
                catch { svcAct = null; }
                if (svcAct != null && !string.IsNullOrWhiteSpace(svcAct.Label))
                {
                    serviceActionItem.Text = svcAct.Label;
                    serviceActionItem.Enabled = svcAct.Enabled;
                    pendingServiceAction = svcAct.Invoke;
                    serviceActionItem.Visible = true;
                    serviceActionSep.Visible = true;
                    if (!string.IsNullOrWhiteSpace(svcAct.SecondaryLabel) && svcAct.SecondaryInvoke != null)
                    {
                        secondaryActionItem.Text = svcAct.SecondaryLabel;
                        secondaryActionItem.Enabled = svcAct.Enabled;
                        pendingSecondaryAction = svcAct.SecondaryInvoke;
                        secondaryActionItem.Visible = true;
                    }
                    else
                    {
                        pendingSecondaryAction = null;
                        secondaryActionItem.Visible = false;
                    }
                }
                else
                {
                    pendingServiceAction = null;
                    pendingSecondaryAction = null;
                    serviceActionItem.Visible = false;
                    secondaryActionItem.Visible = false;
                    serviceActionSep.Visible = false;
                }
                closePref.Text = UiLanguage.T("关闭窗口时最小化到托盘", "Minimize to tray on close");
                closePref.Checked = CloseToTray;
                bool canExit = IsWindowEnabled(main.Handle) &&
                    (!Background || active == null || active == main || active.IsDisposed);
                exit.Enabled = canExit;
                exit.Text = canExit
                    ? UiLanguage.T("关闭控制台", "Close console")
                    : UiLanguage.T("请先关闭子窗口再关闭控制台", "Close dialogs before closing the console");
            };
            icon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (Background) Restore();
                else BringToFront();
            };
            icon.BalloonTipClicked += delegate { Restore(); };
            instance = this;
        }

        internal static bool Handle(ScaledForm form, ref Message m)
        {
            var host = instance;
            if (host == null || host.restoring) return false;
            // A native hide must not clear WinForms' managed Visible flag.
            // ShowDialog interprets that transition as a request to end its modal loop.
            if (m.Msg == 0x18 && m.WParam == IntPtr.Zero && host.hiding) return true;
            if (m.Msg == EnableOfflineMessage && EnableOfflineMessage != 0 && form == host.main)
            {
                if (Background) host.Restore();
                else host.BringToFront();
                Action handler = OfflineSignalHandler;
                if (handler != null)
                {
                    try { handler(); }
                    catch { }
                }
                return true;
            }
            if (m.Msg == RestoreMessage && RestoreMessage != 0 && form == host.main)
            {
                if (Background) host.Restore();
                else host.BringToFront();
                return true;
            }
            // Some restore paths (ShowWindow from the shell, Aero Peek) do not
            // send SC_RESTORE. Catch the resulting SIZE_RESTORED instead so the
            // dialogs that were tucked away with the main window come back.
            if (m.Msg == 0x0005 && form == host.main && m.WParam == IntPtr.Zero &&
                host.minimizedStack.Count > 0 && !host.minimizingStack && !host.restoring)
            {
                host.main.BeginInvoke(new Action(host.RestoreStack));
                return false;
            }
            if (m.Msg != 0x112) return false;
            long command = m.WParam.ToInt64() & 0xfff0;
            if (command == 0xf020)
            {
                // The model library is a modeless tool window. Minimizing it
                // must only collapse its own window and leave the console and
                // any wizard fully operable (downloads keep running).
                if (B3PageControl.FindStandaloneModelLibrary(form) != null) return false;
                // A lone console keeps the native DWM collapse; when other
                // app windows are open they all go down together.
                if (form == host.main && !host.HasVisibleCompanions()) return false;
                host.MinimizeStack(form);
                return true;
            }
            if (command == 0xf120 && form == host.main && host.minimizedStack.Count > 0)
            {
                // The modal owner is disabled, so DefWindowProc alone may not
                // bring the main window back; restore it explicitly and then
                // re-show the dialogs it owns.
                Form owner = host.main;
                owner.BeginInvoke(new Action(host.RestoreStack));
            }
            return false;
        }

        internal static bool IsUserClose(CloseReason reason)
        {
            return reason == CloseReason.UserClosing || reason == CloseReason.None;
        }

        internal static bool HandleClosing(ScaledForm form, FormClosingEventArgs e)
        {
            var host = instance;
            if (host == null || form != host.main || host.exiting) return false;
            if (!IsUserClose(e.CloseReason) || !form.AllowCloseToTray) return false;
            if (!ClosePreferenceKnown)
            {
                // Do not ask while an update or another operation owns the
                // close path; the control form has a more specific warning.
                if (CanPromptCloseChoice != null && !CanPromptCloseChoice()) return false;
                bool remember;
                CloseWindowChoice choice = CloseChoiceForm.ShowChoice(form, out remember);
                if (choice == CloseWindowChoice.Cancel) return true;
                if (remember)
                {
                    SetClosePreference(choice == CloseWindowChoice.Tray);
                }
                else
                {
                    // Apply the choice now but keep the prompt armed: the
                    // next × asks again.
                    CloseToTray = choice == CloseWindowChoice.Tray;
                }
                if (choice == CloseWindowChoice.Exit) return false;
            }
            if (!CloseToTray) return false;
            return HideToTray(form);
        }

        internal static void PreviewClosePreference(bool toTray)
        {
            CloseToTray = toTray;
        }

        internal static void ApplyCommittedClosePreference(bool toTray)
        {
            CloseToTray = toTray;
            ClosePreferenceKnown = true;
        }

        internal static bool SetClosePreference(bool toTray)
        {
            CloseToTray = toTray;
            ClosePreferenceKnown = true;
            try
            {
                return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, new[]
                {
                    new KeyValuePair<string, string>("close_to_tray", toTray ? "1" : "0"),
                    new KeyValuePair<string, string>("close_to_tray_prompted", "1")
                });
            }
            catch
            {
                return false;
            }
        }

        private bool HasVisibleCompanions()
        {
            foreach (Form item in Application.OpenForms)
            {
                if (item == main || B3PageControl.FindStandaloneModelLibrary(item) != null ||
                    !(item is ScaledForm) || item.IsDisposed ||
                    !item.IsHandleCreated) continue;
                if (IsWindowVisible(item.Handle)) return true;
            }
            return false;
        }

        /// <summary>
        /// Captures the visible app windows in real z-order (top first), not
        /// creation order, so a restore can put every window back exactly
        /// where it was.
        /// </summary>
        private static List<Form> CaptureVisibleOrder()
        {
            var byHandle = new Dictionary<IntPtr, Form>();
            foreach (Form item in Application.OpenForms)
            {
                if (!(item is ScaledForm) || item.IsDisposed || !item.IsHandleCreated)
                    continue;
                if (!IsWindowVisible(item.Handle)) continue;
                byHandle[item.Handle] = item;
            }
            var ordered = new List<Form>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                Form item;
                if (byHandle.TryGetValue(hwnd, out item)) ordered.Add(item);
                return true;
            }, IntPtr.Zero);
            return ordered;
        }

        /// <summary>
        /// Minimizing the console or one of its dialogs takes them all down
        /// together, while the model library stays on screen and keeps
        /// downloading. The exact z-order of every window is recorded so the
        /// same arrangement is rebuilt on restore.
        /// </summary>
        private void MinimizeStack(Form source)
        {
            if (minimizingStack || main.IsDisposed || !main.IsHandleCreated) return;
            List<Form> ordered = CaptureVisibleOrder();
            if (ordered.Count == 0) ordered.Add(main);
            if (source != null && !source.IsDisposed && source.IsHandleCreated &&
                IsWindowVisible(source.Handle) && !ordered.Contains(source))
            {
                ordered.Insert(0, source);
            }

            minimizingStack = true;
            // Hiding an owned dialog makes WinForms end its modal loop unless
            // the visibility change is swallowed, exactly like HideToTray.
            hiding = true;
            try
            {
                minimizedStack.Clear();
                minimizedStates.Clear();
                stackOrder.Clear();
                stackOrder.AddRange(ordered);
                mainWasMaximized = main.WindowState == FormWindowState.Maximized;

                foreach (Form item in ordered)
                {
                    if (item == main || item == null || item.IsDisposed ||
                        !item.IsHandleCreated) continue;
                    // The model library is a separate tool window: it keeps
                    // downloading and stays usable while the console and its
                    // dialogs go down together.
                    if (B3PageControl.FindStandaloneModelLibrary(item) != null) continue;
                    minimizedStack.Add(item);
                    minimizedStates.Add(item.WindowState);
                    if (IsWindowVisible(item.Handle))
                    {
                        UiMotion.DisableWindowTransitions(item.Handle);
                        ShowWindow(item.Handle, 0); // SW_HIDE
                    }
                }
                // Keep the native DWM collapse into the taskbar button.
                UiMotion.EnableWindowTransitions(main.Handle);
                ShowWindow(main.Handle, 6); // SW_MINIMIZE
            }
            finally
            {
                hiding = false;
                minimizingStack = false;
            }
        }

        private void RestoreStack()
        {
            if (restoring || main.IsDisposed || !main.IsHandleCreated) return;
            restoring = true;
            try
            {
                if (main.WindowState == FormWindowState.Minimized || IsIconic(main.Handle))
                {
                    ShowWindow(main.Handle, mainWasMaximized ? 3 : 9); // MAXIMIZED / RESTORE
                }
                if (main.TopMost)
                {
                    SetWindowPos(main.Handle, (IntPtr)(-1), 0, 0, 0, 0,
                        0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST | NOSIZE | NOMOVE | NOACTIVATE
                }
                RestoreMinimizedStack();
            }
            finally
            {
                restoring = false;
            }
        }

        private void RestoreMinimizedStack()
        {
            if (minimizedStack.Count == 0)
            {
                stackOrder.Clear();
                return;
            }

            var windows = new List<Form>(minimizedStack);
            var states = new List<FormWindowState>(minimizedStates);
            minimizedStack.Clear();
            minimizedStates.Clear();

            for (int i = 0; i < windows.Count; i++)
            {
                Form item = windows[i];
                if (item == null || item.IsDisposed || !item.IsHandleCreated) continue;
                FormWindowState state = i < states.Count ? states[i] : FormWindowState.Normal;
                ShowWindow(item.Handle, state == FormWindowState.Minimized ? 7 :
                    (state == FormWindowState.Maximized ? 3 : 8)); // MINNOACTIVE / MAXIMIZED / SHOWNA
                ModelLibraryForm library = B3PageControl.FindStandaloneModelLibrary(item);
                if (library != null) library.EnsureEnabled();
            }

            // Rebuild the exact z-order: insert bottom-most first, so the
            // window that was in front before minimizing ends up in front.
            for (int i = stackOrder.Count - 1; i >= 0; i--)
            {
                Form item = stackOrder[i];
                if (item == null || item.IsDisposed || !item.IsHandleCreated) continue;
                if (!IsWindowVisible(item.Handle) || item.WindowState == FormWindowState.Minimized)
                    continue;
                SetWindowPos(item.Handle, IntPtr.Zero, 0, 0, 0, 0,
                    0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE
            }

            Form frontmost = null;
            Form fallback = null;
            for (int i = 0; i < stackOrder.Count; i++)
            {
                Form item = stackOrder[i];
                if (item == null || item.IsDisposed || !item.IsHandleCreated) continue;
                if (!IsWindowVisible(item.Handle) ||
                    item.WindowState == FormWindowState.Minimized) continue;
                if (frontmost == null) frontmost = item;
                if (fallback == null && IsWindowEnabled(item.Handle)) fallback = item;
            }
            stackOrder.Clear();

            Form top = frontmost != null && IsWindowEnabled(frontmost.Handle)
                ? frontmost : fallback;
            if (top == null) return;

            if (top == main)
            {
                main.Activate();
            }
            else
            {
                top.Activate();
            }
            SetForegroundWindow(top.Handle);

            // A modal dialog may pull its owner chain above the window we just
            // activated. Re-assert the window that was in front so the
            // restored layout matches what the user left.
            if (frontmost != null && frontmost != top &&
                !frontmost.IsDisposed && frontmost.IsHandleCreated &&
                IsWindowVisible(frontmost.Handle) &&
                frontmost.WindowState != FormWindowState.Minimized)
            {
                SetWindowPos(frontmost.Handle, IntPtr.Zero, 0, 0, 0, 0,
                    0x0001 | 0x0002 | 0x0010);
            }
        }

        internal static bool HideToTray(Control source)
        {
            var host = instance;
            if (host == null || host.restoring) return false;
            if (Background) return true;
            try
            {
                var windows = CaptureVisibleOrder();
                if (windows.Count == 0 && !host.main.IsDisposed && host.main.IsHandleCreated)
                    windows.Add(host.main);
                if (windows.Count == 0) return false;
                host.icon.Visible = true;
                Form activeForm = Form.ActiveForm;
                host.active = (activeForm is ScaledForm && windows.Contains(activeForm))
                    ? activeForm
                    : (source != null && windows.Contains(source as Form) ? (Form)source : windows[0]);
                // Capture first: hiding an owner can also hide its owned windows.
                host.hidden.AddRange(windows);
                host.hiding = true;
                for (int i = windows.Count - 1; i >= 0; i--)
                {
                    UiMotion.DisableWindowTransitions(windows[i].Handle);
                    ShowWindow(windows[i].Handle, 0);
                }
                host.hiding = false;
                var scaled = host.active as ScaledForm;
                Update(host.active, scaled != null && !string.IsNullOrEmpty(scaled.TrayStatus)
                    ? scaled.TrayStatus : host.active.Text);
                if (!host.trayHintShown)
                {
                    host.trayHintShown = true;
                    Notify(UiLanguage.T(
                        "已最小化到右下角托盘继续运行，点击托盘图标可随时恢复。",
                        "Minimized to the system tray. Click the tray icon to restore."), ToolTipIcon.Info);
                }
                return true;
            }
            catch
            {
                host.hiding = false;
                host.Restore();
                return false;
            }
        }

        /// <summary>
        /// Arms the tray host before Application.Run(main) so a --minimized
        /// launch starts directly inside the system tray without flashing a
        /// visible window or showing a startup balloon tip.
        /// </summary>
        internal void PrepareStartMinimized()
        {
            if (main == null || main.IsDisposed) return;
            startMinimizedPending = true;
            if (!hidden.Contains(main)) hidden.Add(main);
            active = main;
            icon.Visible = true;
            Update(main, UiLanguage.T("后台运行中", "Running in background"));
        }

        internal static void Shown(ScaledForm form)
        {
            if (!Background || instance.restoring) return;
            var host = instance;
            if (!host.hidden.Contains(form)) host.hidden.Add(form);
            host.active = form;
            host.hiding = true;
            try { ShowWindow(form.Handle, 0); }
            finally { host.hiding = false; }
            if (host.startMinimizedPending && form == host.main)
            {
                host.startMinimizedPending = false;
                var scaled = form as ScaledForm;
                Update(form, scaled != null && !string.IsNullOrEmpty(scaled.TrayStatus)
                    ? scaled.TrayStatus : UiLanguage.T("后台运行中", "Running in background"));
                return;
            }
            Update(form, form.Text);
            var notice = form as NoticeDialog;
            if (notice != null)
            {
                string note = !string.IsNullOrWhiteSpace(notice.NoticeTitle)
                    ? UiLanguage.T(notice.NoticeTitle + "，点击查看详情。", notice.NoticeTitle + ". Click for details.")
                    : UiLanguage.T("后台任务出现错误，点击查看详情。", "A background task failed. Click for details.");
                Notify(note, ToolTipIcon.Error);
            }
            else
            {
                Notify(form.Text, ToolTipIcon.Info);
            }
        }

        internal static void Closed(ScaledForm form)
        {
            var host = instance;
            if (host == null || form == null) return;
            host.hidden.Remove(form);
            if (host.active == form)
            {
                host.active = null;
                for (int i = host.hidden.Count - 1; i >= 0; i--)
                {
                    Form candidate = host.hidden[i];
                    if (candidate != null && !candidate.IsDisposed && candidate.IsHandleCreated)
                    {
                        host.active = candidate;
                        break;
                    }
                }
                if (Background && host.active != null)
                {
                    var scaled = host.active as ScaledForm;
                    Update(host.active, scaled != null && !string.IsNullOrEmpty(scaled.TrayStatus)
                        ? scaled.TrayStatus : host.active.Text);
                }
            }
            if (host.hidden.Count == 0 && !host.restoring)
            {
                host.active = null;
            }
        }

        internal static void Update(Control source, string status)
        {
            Form form = source as Form;
            if (form == null && source != null) form = source.FindForm();
            var scaled = form as ScaledForm;
            if (scaled != null) scaled.TrayStatus = status;
            var host = instance;
            if (host == null) return;
            if (form == null) form = host.main;
            if (Background)
            {
                if (host.active == null || host.active.IsDisposed || !host.active.IsHandleCreated)
                    host.active = form;
                if (host.active != form) return;
            }
            else if (form != host.main && form != Form.ActiveForm)
            {
                return;
            }
            string clean = (status ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (clean.StartsWith("Basalt · ", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(9).Trim();
            else if (clean.StartsWith("Basalt ", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(7).Trim();
            else if (string.Equals(clean, "Basalt", StringComparison.OrdinalIgnoreCase))
                clean = "";
            string text = clean.Length == 0 ? "Basalt" : "Basalt · " + clean;
            if (text.Length > 63) text = text.Substring(0, 60) + "...";
            try { if (host.icon.Text != text) host.icon.Text = text; }
            catch (System.ComponentModel.Win32Exception) { }
        }

        internal static void Notify(string text, ToolTipIcon tipIcon = ToolTipIcon.Info)
        {
            if (!Background || SuppressNotifications || string.IsNullOrWhiteSpace(text)) return;
            try { instance.icon.ShowBalloonTip(4000, "Basalt", text, tipIcon); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        internal static void RestoreIfBackground()
        {
            if (Background) instance.Restore();
        }

        internal void BringToFront()
        {
            if (main.IsDisposed || !main.IsHandleCreated) return;
            if (main.WindowState == FormWindowState.Minimized || IsIconic(main.Handle))
                ShowWindow(main.Handle, 9);
            var popup = GetLastActivePopup(main.Handle);
            SetForegroundWindow(popup != IntPtr.Zero && IsWindowVisible(popup) ? popup : main.Handle);
            if (IsWindowEnabled(main.Handle)) main.Activate();
        }

        internal void ExitFromTray()
        {
            if (main.IsDisposed || !main.IsHandleCreated) return;
            exiting = true;
            try
            {
                Restore();
                if (!main.IsDisposed && main.IsHandleCreated && IsWindowEnabled(main.Handle))
                    main.Close();
            }
            finally
            {
                exiting = false;
            }
        }

        internal void Restore()
        {
            if (restoring || main.IsDisposed || !main.IsHandleCreated) return;
            restoring = true;
            try
            {
                // Windows are about to get taskbar buttons again; drop the
                // tray icon in the same step so they never coexist.
                icon.Visible = false;
                Form target = null;
                foreach (Form item in hidden)
                {
                    if (item.IsDisposed || !item.IsHandleCreated) continue;
                    ShowWindow(item.Handle, 8); // SW_SHOWNA preserves maximized state.
                    if (target == null && IsWindowEnabled(item.Handle)) target = item;
                }
                // Same z-order as before hiding, so the window that was in
                // front comes back in front.
                for (int i = hidden.Count - 1; i >= 0; i--)
                {
                    Form item = hidden[i];
                    if (item == null || item.IsDisposed || !item.IsHandleCreated) continue;
                    if (!IsWindowVisible(item.Handle) ||
                        item.WindowState == FormWindowState.Minimized) continue;
                    SetWindowPos(item.Handle, IntPtr.Zero, 0, 0, 0, 0,
                        0x0001 | 0x0002 | 0x0010);
                }
                hidden.Clear();
                if (target == null) target = main;
                if (active != null && !active.IsDisposed && active.IsHandleCreated && IsWindowEnabled(active.Handle))
                    target = active;
                active = null;
                if (main.WindowState == FormWindowState.Minimized || IsIconic(main.Handle)) ShowWindow(main.Handle, 9);
                if (main.TopMost)
                {
                    SetWindowPos(main.Handle, (IntPtr)(-1), 0, 0, 0, 0,
                        0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST | NOSIZE | NOMOVE | NOACTIVATE
                }
                RestoreMinimizedStack();
                var popup = GetLastActivePopup(target.Handle);
                SetForegroundWindow(popup != IntPtr.Zero && IsWindowVisible(popup) ? popup : target.Handle);
                if (IsWindowEnabled(target.Handle)) target.Activate();
                startMinimizedPending = false;
                if (!main.IsDisposed && main.IsHandleCreated) main.Invalidate(true);
            }
            finally { restoring = false; }
        }

        public void Dispose()
        {
            instance = null;
            ServiceActionProvider = null;
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            menuFont.Dispose();
            hidden.Clear();
        }

        internal static void ApplyTheme()
        {
            if (instance != null)
            {
                instance.ApplyMenuTheme();
            }
        }

        private void ApplyMenuTheme()
        {
            if (menu == null || menu.IsDisposed) return;
            menu.BackColor = DashboardPalette.CardBack;
            menu.ForeColor = DashboardPalette.Ink;
            menu.Invalidate(true);
        }

        private sealed class DarkTrayMenuRenderer : ToolStripProfessionalRenderer
        {
            internal DarkTrayMenuRenderer() : base(new DarkMenuColorTable()) { }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                using (var pen = new Pen(DashboardPalette.Accent, 1.8f))
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    e.Graphics.DrawLines(pen, new[]
                    {
                        new Point(r.Left + r.Width / 4, r.Top + r.Height / 2),
                        new Point(r.Left + r.Width * 7 / 16, r.Bottom - r.Height / 4),
                        new Point(r.Right - r.Width / 5, r.Top + r.Height / 4)
                    });
                }
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled
                    ? DashboardPalette.Ink
                    : DashboardPalette.DisabledFore;
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.TextColor, e.TextFormat);
            }
        }
    }

    internal sealed class TrayServiceAction
    {
        internal string Label;
        internal bool Enabled;
        internal Action Invoke;
        internal string SecondaryLabel;
        internal Action SecondaryInvoke;
    }
}
