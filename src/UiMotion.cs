using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal static class UiPaint
    {
        private const int WmSetRedraw = 0x000B;
        private static readonly Dictionary<Control, int> SuspendDepth =
            new Dictionary<Control, int>();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Freezes a window while several controls are swapped in one go.
        /// Without it the intermediate layout states reach the screen as a
        /// short flash or leftover fragments. Nested calls are reference
        /// counted so a helper such as ShowCompleted can safely wrap another
        /// update without re-enabling painting halfway through.
        /// </summary>
        internal static void Suspend(Control control)
        {
            if (control == null || !control.IsHandleCreated)
            {
                return;
            }
            int depth;
            SuspendDepth.TryGetValue(control, out depth);
            SuspendDepth[control] = depth + 1;
            if (depth == 0)
            {
                SendMessage(control.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            }
        }

        internal static void Resume(Control control)
        {
            if (control == null || !control.IsHandleCreated)
            {
                return;
            }
            int depth;
            if (!SuspendDepth.TryGetValue(control, out depth) || depth <= 0)
            {
                return;
            }
            depth--;
            if (depth > 0)
            {
                SuspendDepth[control] = depth;
                return;
            }
            SuspendDepth.Remove(control);
            SendMessage(control.Handle, WmSetRedraw, (IntPtr)1, IntPtr.Zero);
            control.Invalidate(true);
        }

        internal static void Batch(Control control, Action action)
        {
            Suspend(control);
            try
            {
                action();
            }
            finally
            {
                Resume(control);
            }
        }
    }

    internal enum UiMotionCurve
    {
        /// <summary>
        /// Apple-style fast-start deceleration curve: cubic-bezier(0.23, 1.0, 0.32, 1.0).
        /// Responds immediately on the first frame and settles smoothly without a dead-zone lag.
        /// </summary>
        AppleEaseOut,

        /// <summary>
        /// Apple-style asymmetric ease-in-out: cubic-bezier(0.42, 0.0, 0.2, 1.0).
        /// </summary>
        AppleEaseInOut,

        /// <summary>
        /// Calm page-transition curve: cubic-bezier(0.32, 0.72, 0.0, 1.0).
        /// Starts gently, moves continuously and settles without overshoot.
        /// </summary>
        ApplePage,

        /// <summary>
        /// Classic symmetric smoothstep: t*t*(3 - 2*t).
        /// </summary>
        SmoothStep,

        /// <summary>
        /// Windows 11 Fluent entrance curve: cubic-bezier(0.1, 0.9, 0.2, 1.0).
        /// Fast response with a long, calm deceleration; no overshoot.
        /// </summary>
        Windows11Decelerate,

        /// <summary>
        /// Windows 11 Fluent exit curve: cubic-bezier(0.7, 0.0, 1.0, 0.5).
        /// Leaves quickly and deliberately so the outgoing frame clears the way.
        /// </summary>
        Windows11Accelerate,

        /// <summary>
        /// Windows 11 Fluent easy-ease curve: cubic-bezier(0.8, 0.0, 0.2, 1.0).
        /// Gentle start, smooth middle and soft landing; used for opacity and
        /// in-place resizing where abrupt early motion would read as a flash.
        /// </summary>
        Windows11Standard,

        /// <summary>
        /// Windows 11 DWM-style close curve: cubic-bezier(0.40, 0.0, 0.20, 1.0).
        /// Starts noticeably right away, glides smoothly through the middle,
        /// and settles cleanly without a lingering ghost tail.
        /// </summary>
        Windows11Exit,

        /// <summary>
        /// Raw linear timeline, for phase-based animations that apply their
        /// own Fluent curves to each phase.
        /// </summary>
        Linear
    }

    internal static class UiMotion
    {
        private const double MaxFrameMilliseconds = 33.33;
        private const int MinRetargetMilliseconds = 55;

        // Shared motion tokens. Kept small and boring on purpose: hover/press
        // feedback is fast and near-imperceptible; state changes stay under
        // 200 ms so the interface never feels like it is waiting on animation.
        internal const int HoverInMs = 120;
        internal const int HoverOutMs = 150;
        internal const int PressDownMs = 100;
        internal const int PressUpMs = 120;
        internal const int StateMs = 160;
        internal const int PaletteMs = 140;
        internal const int StatusMs = 180;
        internal const int PageEntranceMs = 150;
        internal const int PopupEntranceMs = 110;
        internal const int DialogCloseFadeMs = 135;
        internal const int ZoomMs = 180;

        private sealed class Entry
        {
            public Control Owner;
            public string Key;
            public bool IsSpring;

            // Shared state
            public float To;
            public Action<float> Apply;
            public long LastTick;
            public float Last;
            public float Span;

            // Timed curve state
            public float From;
            public int Duration;
            public double Elapsed;
            public UiMotionCurve Curve;

            // Analytical spring state (Apple SwiftUI / UIKit response + dampingFraction)
            public double Velocity;
            public double Response;
            public double DampingFraction;
            public double RestEpsilon;
            public double RestVelocity;
            public bool HighPrecision;
        }

        private static readonly List<Entry> Entries = new List<Entry>();
        private static readonly List<Entry> TickBuffer = new List<Entry>(16);
        private static readonly System.Windows.Forms.Timer Ticker;
        private static bool highResTimerActive;
        private static bool keyboardTriggered;

        /// <summary>
        /// True only while a control is dispatching a click initiated from the
        /// keyboard (Space/Enter). Page hosts skip their entrance in that case
        /// so keyboard navigation stays instant, matching the other controls.
        /// </summary>
        internal static bool KeyboardTriggered { get { return keyboardTriggered; } }

        internal static void WithKeyboardTrigger(Action action)
        {
            bool previous = keyboardTriggered;
            keyboardTriggered = true;
            try
            {
                action();
            }
            finally
            {
                keyboardTriggered = previous;
            }
        }

        static UiMotion()
        {
            Ticker = new System.Windows.Forms.Timer();
            Ticker.Interval = 16;
            Ticker.Tick += delegate { Tick(); };
            Application.ApplicationExit += delegate { EndHighResTimer(); };
        }

        // WinForms reports Visible=true on a detached control. Restoring saved
        // values before parenting (or in Load) must never enqueue a first-frame
        // animation from a constructor default.
        internal static bool CanAnimate(Control owner)
        {
            if (!owner.IsHandleCreated || !owner.Visible) return false;
            Form form = owner.FindForm();
            if (form == null || !form.Visible) return false;
            var scaled = form as ScaledForm;
            return (scaled == null || scaled.HasBeenShown) && Enabled;
        }

        /// <summary>
        /// Animates a value with the default Windows 11 Fluent deceleration
        /// curve, keeping hover and selection feedback consistent with the
        /// system motion language.
        /// </summary>
        internal static void Animate(Control owner, string key, float from, float to,
            int duration, Action<float> apply,
            UiMotionCurve curve = UiMotionCurve.Windows11Decelerate, bool highPrecision = false)
        {
            if (owner == null || owner.IsDisposed || apply == null)
            {
                return;
            }

            if (duration <= 0 || !CanAnimate(owner))
            {
                Stop(owner, key);
                apply(to);
                return;
            }

            Entry current = FindEntry(owner, key);
            if (current != null)
            {
                if (!current.IsSpring && Math.Abs(current.To - to) < 0.0001f)
                {
                    return;
                }

                float now = current.Last;
                if (Math.Abs(to - now) < 0.0001f)
                {
                    Stop(owner, key);
                    apply(to);
                    return;
                }

                float remaining = Math.Abs(to - now);
                float span = Math.Max(0.0001f, current.Span);
                int adjusted = Math.Min(duration, Math.Max(MinRetargetMilliseconds,
                    (int)Math.Round(duration * Math.Min(1f, Math.Sqrt(remaining / span)))));
                current.IsSpring = false;
                current.From = now;
                current.To = to;
                current.Duration = adjusted;
                current.Curve = curve;
                current.Apply = apply;
                current.LastTick = Stopwatch.GetTimestamp();
                current.Elapsed = 0;
                current.Velocity = 0;
                current.Span = Math.Max(span, remaining);
                current.HighPrecision = highPrecision;
                RefreshTickerMode();
                return;
            }

            if (Math.Abs(to - from) < 0.0001f)
            {
                return;
            }

            Entries.Add(new Entry
            {
                Owner = owner,
                Key = key,
                IsSpring = false,
                From = from,
                To = to,
                Duration = duration,
                Curve = curve,
                Apply = apply,
                LastTick = Stopwatch.GetTimestamp(),
                Last = from,
                Span = Math.Max(0.0001f, Math.Abs(to - from)),
                HighPrecision = highPrecision
            });
            StartTicker();
        }

        /// <summary>
        /// Animates a value using an analytical damped harmonic spring modeled after
        /// Apple SwiftUI / UIKit (.spring(response:, dampingFraction:)).
        /// Retargeting mid-flight preserves current position AND velocity for
        /// completely continuous, interruption-safe motion.
        /// </summary>
        internal static void Spring(Control owner, string key, float from, float to,
            float response, float dampingFraction, Action<float> apply,
            float epsilon = 0.0005f, bool highPrecision = false)
        {
            if (owner == null || owner.IsDisposed || apply == null)
            {
                return;
            }

            if (response <= 0.01f || !CanAnimate(owner))
            {
                Stop(owner, key);
                apply(to);
                return;
            }

            // Allow critically damped (1.0) springs for structural transitions and
            // subtle underdamped micro-elasticity (0.70-0.95) for small toggles/pills.
            double clampedResponse = Math.Max(0.05, response);
            double clampedDamping = Math.Max(0.70, Math.Min(2.0, dampingFraction));
            double restEps = Math.Max(0.0001, epsilon);
            double restVel = restEps * 6.0;

            Entry current = FindEntry(owner, key);
            if (current != null)
            {
                if (current.IsSpring && Math.Abs(current.To - to) < restEps * 0.25)
                {
                    current.Apply = apply;
                    return;
                }

                // Preserve both position and velocity on retargeting.
                float now = current.Last;
                double vel = current.IsSpring ? current.Velocity : EstimateTimedVelocity(current);
                if (Math.Abs(to - now) < restEps && Math.Abs(vel) < restVel)
                {
                    Stop(owner, key);
                    apply(to);
                    return;
                }

                current.IsSpring = true;
                current.To = to;
                current.Velocity = vel;
                current.Response = clampedResponse;
                current.DampingFraction = clampedDamping;
                current.RestEpsilon = restEps;
                current.RestVelocity = restVel;
                current.Apply = apply;
                current.LastTick = Stopwatch.GetTimestamp();
                current.Span = Math.Max(current.Span, Math.Abs(to - now));
                current.HighPrecision = highPrecision;
                RefreshTickerMode();
                return;
            }

            if (Math.Abs(to - from) < restEps)
            {
                if (Math.Abs(to - from) > 0f)
                {
                    apply(to);
                }
                return;
            }

            Entries.Add(new Entry
            {
                Owner = owner,
                Key = key,
                IsSpring = true,
                From = from,
                To = to,
                Last = from,
                Velocity = 0.0,
                Response = clampedResponse,
                DampingFraction = clampedDamping,
                RestEpsilon = restEps,
                RestVelocity = restVel,
                Apply = apply,
                LastTick = Stopwatch.GetTimestamp(),
                Span = Math.Max(0.0001f, Math.Abs(to - from)),
                HighPrecision = highPrecision
            });
            StartTicker();
        }

        internal static void Stop(Control owner, string key = null)
        {
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                if (Entries[i].Owner == owner &&
                    (key == null || Entries[i].Key == key))
                {
                    Entries.RemoveAt(i);
                }
            }
            RefreshTickerMode();
        }

        internal static bool Enabled
        {
            get
            {
                try
                {
                    if (!SystemInformation.UIEffectsEnabled)
                    {
                        return false;
                    }
                    // Windows 11 exposes its "Animation effects" switch through
                    // SPI_GETCLIENTAREAANIMATION. Respect it together with the
                    // classic UI effects flag so turning system animations off
                    // also disables the launcher's custom motion.
                    bool clientAreaAnimation;
                    if (SystemParametersInfo(SpiGetClientAreaAnimation, 0,
                        out clientAreaAnimation, 0))
                    {
                        return clientAreaAnimation;
                    }
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static void DisableWindowTransitions(IntPtr handle)
        {
            SetWindowTransitions(handle, true);
        }

        internal static void EnableWindowTransitions(IntPtr handle)
        {
            // Let DWM play the native Windows 11 open, close, minimize and
            // restore transitions instead of replacing them with a custom
            // window animation. DWM follows the system animation setting.
            SetWindowTransitions(handle, false);
        }

        private static void SetWindowTransitions(IntPtr handle, bool disabled)
        {
            const int DwmTransitionsForcedDisabled = 3;
            int value = disabled ? 1 : 0;
            try
            {
                DwmSetWindowAttribute(handle, DwmTransitionsForcedDisabled, ref value, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private const int DwmCloak = 13;
        private const uint RdwInvalidate = 0x0001;
        private const uint RdwErase = 0x0004;
        private const uint RdwAllChildren = 0x0080;
        private const uint RdwUpdateNow = 0x0100;
        private const uint RdwFrame = 0x0400;

        internal static bool SetWindowCloaked(IntPtr handle, bool cloaked)
        {
            if (handle == IntPtr.Zero) return false;
            int value = cloaked ? 1 : 0;
            try
            {
                return DwmSetWindowAttribute(handle, DwmCloak, ref value, sizeof(int)) == 0;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        internal static bool PaintAndRevealCloakedWindow(Form form, ref bool cloaked)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated)
            {
                cloaked = false;
                return false;
            }
            bool visible = form.Visible && IsWindowVisible(form.Handle);
            if (visible)
            {
                RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero,
                    RdwErase | RdwInvalidate | RdwUpdateNow | RdwAllChildren | RdwFrame);
                form.Update();
                GdiFlush();
                if (cloaked)
                {
                    try { DwmFlush(); } catch { }
                    cloaked = false;
                    SetWindowCloaked(form.Handle, false);
                }
            }
            else if (cloaked)
            {
                cloaked = false;
                SetWindowCloaked(form.Handle, false);
            }
            return visible;
        }

        internal static void ClearCloakIfNeeded(Form form, ref bool cloaked)
        {
            if (!cloaked) return;
            cloaked = false;
            if (form != null && !form.IsDisposed && form.IsHandleCreated)
            {
                SetWindowCloaked(form.Handle, false);
            }
        }

        private const int GwlExStyle = -20;
        private const int WsExLayered = 0x00080000;
        private const int WsExTransparent = 0x00000020;
        private const uint LwaAlpha = 0x00000002;

        internal static void PaintWindowSynchronously(Form form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero,
                RdwErase | RdwInvalidate | RdwUpdateNow | RdwAllChildren | RdwFrame);
            GdiFlush();
        }

        internal static bool EnableLayeredAlpha(IntPtr handle, byte initialAlpha, bool passThroughInput = false)
        {
            if (handle == IntPtr.Zero) return false;
            try
            {
                int ex = GetWindowLong(handle, GwlExStyle);
                int next = ex | WsExLayered | (passThroughInput ? WsExTransparent : 0);
                if (next != ex)
                {
                    SetWindowLong(handle, GwlExStyle, next);
                }
                return SetLayeredWindowAttributes(handle, 0, initialAlpha, LwaAlpha);
            }
            catch
            {
                return false;
            }
        }

        internal static void SetWindowAlpha(IntPtr handle, byte alpha)
        {
            if (handle == IntPtr.Zero) return;
            try { SetLayeredWindowAttributes(handle, 0, alpha, LwaAlpha); }
            catch { }
        }

        internal static void RestoreOpaque(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                int ex = GetWindowLong(handle, GwlExStyle);
                if ((ex & WsExTransparent) != 0)
                {
                    SetWindowLong(handle, GwlExStyle, ex & ~WsExTransparent);
                }
                if ((ex & WsExLayered) != 0)
                {
                    SetLayeredWindowAttributes(handle, 0, 255, LwaAlpha);
                }
            }
            catch
            {
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey,
            byte bAlpha, uint dwFlags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
            ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("gdi32.dll")]
        private static extern bool GdiFlush();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate,
            IntPtr hrgnUpdate, uint flags);

        private const uint SpiGetClientAreaAnimation = 0x1042;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint param,
            [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        private const int EnumCurrentSettings = -1;
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwcpRound = 2;
        private const int DwmwcpRoundSmall = 3;

        private static int cachedRefreshHz;

        private static int DetectRefreshHz()
        {
            if (cachedRefreshHz > 0) return cachedRefreshHz;
            int hz = 60;
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettings(null, EnumCurrentSettings, ref dm) &&
                    dm.dmDisplayFrequency >= 60 && dm.dmDisplayFrequency <= 360)
                {
                    hz = dm.dmDisplayFrequency;
                }
            }
            catch
            {
            }
            cachedRefreshHz = Math.Max(60, Math.Min(165, hz));
            return cachedRefreshHz;
        }

        /// <summary>
        /// Applies native hardware anti-aliased rounded corners on Windows 11 (Build 22000+).
        /// Returns false on Windows 10 so callers can fall back to Region clipping.
        /// </summary>
        internal static bool ApplyRoundedCorners(IntPtr handle, bool smallRadius = false)
        {
            if (handle == IntPtr.Zero) return false;
            try
            {
                Version os = Environment.OSVersion.Version;
                if (os.Major < 10 || (os.Major == 10 && os.Build < 22000)) return false;
                int preference = smallRadius ? DwmwcpRoundSmall : DwmwcpRound;
                return DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int)) == 0;
            }
            catch
            {
                return false;
            }
        }

        private static readonly float[] SrgbToLinear = BuildSrgbToLinearLut();

        private static float[] BuildSrgbToLinearLut()
        {
            float[] lut = new float[256];
            for (int i = 0; i < 256; i++)
            {
                double s = i / 255.0;
                lut[i] = (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4));
            }
            return lut;
        }

        private static int LinearToSrgbByte(float linear)
        {
            if (linear <= 0f) return 0;
            if (linear >= 1f) return 255;
            double s = linear <= 0.0031308f
                ? linear * 12.92
                : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
            int b = (int)Math.Round(s * 255.0);
            if (b < 0) return 0;
            if (b > 255) return 255;
            return b;
        }

        internal static Color Blend(Color from, Color to, float amount)
        {
            float t = Math.Max(0f, Math.Min(1f, amount));
            if (t <= 0f) return from;
            if (t >= 1f) return to;
            float inv = 1f - t;
            int a = (int)Math.Round(from.A * inv + to.A * t);
            int r = LinearToSrgbByte(SrgbToLinear[from.R] * inv + SrgbToLinear[to.R] * t);
            int g = LinearToSrgbByte(SrgbToLinear[from.G] * inv + SrgbToLinear[to.G] * t);
            int b = LinearToSrgbByte(SrgbToLinear[from.B] * inv + SrgbToLinear[to.B] * t);
            return Color.FromArgb(a, r, g, b);
        }

        internal static float Clamp01(float value)
        {
            return value < 0f ? 0f : (value > 1f ? 1f : value);
        }

        internal static float EvaluateCurve(float t, UiMotionCurve curve)
        {
            t = Clamp01(t);
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            switch (curve)
            {
                case UiMotionCurve.AppleEaseOut:
                    return CubicBezier(t, 0.23, 1.0, 0.32, 1.0);
                case UiMotionCurve.AppleEaseInOut:
                    return CubicBezier(t, 0.42, 0.0, 0.20, 1.0);
                case UiMotionCurve.ApplePage:
                    return CubicBezier(t, 0.32, 0.72, 0.0, 1.0);
                case UiMotionCurve.Windows11Decelerate:
                    return CubicBezier(t, 0.10, 0.90, 0.20, 1.00);
                case UiMotionCurve.Windows11Accelerate:
                    return CubicBezier(t, 0.70, 0.00, 1.00, 0.50);
                case UiMotionCurve.Windows11Standard:
                    return CubicBezier(t, 0.80, 0.00, 0.20, 1.00);
                case UiMotionCurve.Windows11Exit:
                    return CubicBezier(t, 0.40, 0.00, 0.20, 1.00);
                case UiMotionCurve.Linear:
                    return t;
                default:
                    return t * t * (3f - 2f * t);
            }
        }

        private static float CubicBezier(float x, double x1, double y1, double x2, double y2)
        {
            // Solve B_x(u) = x via Newton-Raphson (clamped to [0, 1]).
            double ax = 3.0 * x1 - 3.0 * x2 + 1.0;
            double bx = 3.0 * x2 - 6.0 * x1;
            double cx = 3.0 * x1;

            double u = x;
            for (int i = 0; i < 5; i++)
            {
                double currentX = ((ax * u + bx) * u + cx) * u;
                double err = currentX - x;
                if (Math.Abs(err) < 1e-5) break;
                double dx = (3.0 * ax * u + 2.0 * bx) * u + cx;
                if (Math.Abs(dx) < 1e-6) break;
                u -= err / dx;
                if (u < 0.0) u = 0.0;
                else if (u > 1.0) u = 1.0;
            }

            double ay = 3.0 * y1 - 3.0 * y2 + 1.0;
            double by = 3.0 * y2 - 6.0 * y1;
            double cy = 3.0 * y1;
            return (float)(((ay * u + by) * u + cy) * u);
        }

        private static double EstimateTimedVelocity(Entry entry)
        {
            if (entry.Duration <= 0) return 0.0;
            float t = (float)Math.Min(1.0, entry.Elapsed / entry.Duration);
            float dt = 0.01f;
            float t0 = Math.Max(0f, t - dt);
            float t1 = Math.Min(1f, t + dt);
            if (t1 <= t0) return 0.0;
            float dCurve = (EvaluateCurve(t1, entry.Curve) - EvaluateCurve(t0, entry.Curve)) / (t1 - t0);
            return (entry.To - entry.From) * dCurve / (entry.Duration / 1000.0);
        }

        private static Entry FindEntry(Control owner, string key)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Owner == owner && Entries[i].Key == key)
                {
                    return Entries[i];
                }
            }
            return null;
        }

        private static void StartTicker()
        {
            RefreshTickerMode();
            if (!Ticker.Enabled)
            {
                Ticker.Start();
            }
        }

        /// <summary>
        /// Adapts timer cadence to the display refresh rate (60Hz-165Hz) and engages
        /// the 1ms system timer resolution while high-refresh or high-precision animations run.
        /// </summary>
        private static void RefreshTickerMode()
        {
            if (Entries.Count == 0)
            {
                StopTicker();
                return;
            }
            bool highPrecision = false;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].HighPrecision)
                {
                    highPrecision = true;
                    break;
                }
            }
            int refreshHz = DetectRefreshHz();
            int nativeMs = Math.Max(6, Math.Min(15, (int)Math.Floor(1000.0 / refreshHz)));
            int interval = highPrecision ? nativeMs : (refreshHz >= 90 ? Math.Max(8, nativeMs) : 16);
            if (Ticker.Interval != interval)
            {
                Ticker.Interval = interval;
            }
            if (highPrecision || refreshHz >= 90)
            {
                BeginHighResTimer();
            }
            else
            {
                EndHighResTimer();
            }
        }

        private static void StopTicker()
        {
            if (Ticker.Enabled)
            {
                Ticker.Stop();
            }
            EndHighResTimer();
        }

        private static void BeginHighResTimer()
        {
            if (highResTimerActive) return;
            try
            {
                if (timeBeginPeriod(1) == 0)
                {
                    highResTimerActive = true;
                }
            }
            catch { }
        }

        private static void EndHighResTimer()
        {
            if (!highResTimerActive) return;
            highResTimerActive = false;
            try
            {
                timeEndPeriod(1);
            }
            catch { }
        }

        private static bool StepSpring(Entry entry, double dtSeconds)
        {
            double x0 = entry.Last - entry.To;
            double v0 = entry.Velocity;
            double omega0 = (2.0 * Math.PI) / entry.Response;
            double zeta = entry.DampingFraction;

            double x;
            double v;

            if (Math.Abs(zeta - 1.0) < 0.0005)
            {
                // Critically damped
                double decay = Math.Exp(-omega0 * dtSeconds);
                double c = v0 + omega0 * x0;
                x = decay * (x0 + c * dtSeconds);
                v = decay * (v0 - omega0 * c * dtSeconds);
            }
            else if (zeta < 1.0)
            {
                // Underdamped
                double omegaD = omega0 * Math.Sqrt(1.0 - zeta * zeta);
                double decay = Math.Exp(-zeta * omega0 * dtSeconds);
                double a = x0;
                double b = (v0 + zeta * omega0 * x0) / omegaD;
                double cos = Math.Cos(omegaD * dtSeconds);
                double sin = Math.Sin(omegaD * dtSeconds);
                x = decay * (a * cos + b * sin);
                v = decay * ((b * omegaD - zeta * omega0 * a) * cos - (a * omegaD + zeta * omega0 * b) * sin);
            }
            else
            {
                // Overdamped
                double root = Math.Sqrt(zeta * zeta - 1.0);
                double r1 = -omega0 * (zeta - root);
                double r2 = -omega0 * (zeta + root);
                double c1 = (v0 - r2 * x0) / (r1 - r2);
                double c2 = x0 - c1;
                double e1 = Math.Exp(r1 * dtSeconds);
                double e2 = Math.Exp(r2 * dtSeconds);
                x = c1 * e1 + c2 * e2;
                v = c1 * r1 * e1 + c2 * r2 * e2;
            }

            if (Math.Abs(x) <= entry.RestEpsilon && Math.Abs(v) <= entry.RestVelocity)
            {
                entry.Last = entry.To;
                entry.Velocity = 0.0;
                return true;
            }

            entry.Last = (float)(entry.To + x);
            entry.Velocity = v;
            return false;
        }

        private static void Tick()
        {
            if (Entries.Count == 0)
            {
                StopTicker();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            bool motionEnabled = Enabled;
            TickBuffer.Clear();
            TickBuffer.AddRange(Entries);
            foreach (Entry entry in TickBuffer)
            {
                if (!Entries.Contains(entry))
                {
                    continue;
                }
                if (entry.Owner.IsDisposed)
                {
                    Entries.Remove(entry);
                    continue;
                }

                double step = (now - entry.LastTick) * 1000.0 / Stopwatch.Frequency;
                entry.LastTick = now;
                double clampedMs = Math.Max(0.0, Math.Min(step, MaxFrameMilliseconds));

                bool finished;
                if (!motionEnabled || !entry.Owner.Visible)
                {
                    // Honour the system "Animation effects" switch even when it
                    // is turned off while an animation is already in flight.
                    finished = true;
                    entry.Last = entry.To;
                    entry.Velocity = 0.0;
                }
                else if (entry.IsSpring)
                {
                    finished = StepSpring(entry, clampedMs / 1000.0);
                }
                else
                {
                    entry.Elapsed += clampedMs;
                    float t = (float)Math.Min(1.0, entry.Elapsed / entry.Duration);
                    finished = t >= 1f;
                    float eased = EvaluateCurve(t, entry.Curve);
                    entry.Last = finished ? entry.To : entry.From + (entry.To - entry.From) * eased;
                }

                if (finished)
                {
                    Entries.Remove(entry);
                }

                try
                {
                    entry.Apply(entry.Last);
                }
                catch
                {
                    Entries.Remove(entry);
                }
            }

            RefreshTickerMode();
        }
    }
}
