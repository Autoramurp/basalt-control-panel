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

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Freezes a window while several controls are swapped in one go.
        /// Without it the intermediate layout states reach the screen as a
        /// short flash or leftover fragments.
        /// </summary>
        internal static void Suspend(Control control)
        {
            if (control != null && control.IsHandleCreated)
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
            SendMessage(control.Handle, WmSetRedraw, (IntPtr)1, IntPtr.Zero);
            control.Invalidate(true);
        }
    }

    internal static class UiMotion
    {
        private const double MaxFrameMilliseconds = 26;
        private const int MinRetargetMilliseconds = 65;

        private sealed class Entry
        {
            public Control Owner;
            public string Key;
            public float From;
            public float To;
            public int Duration;
            public Action<float> Apply;
            public long LastTick;
            public double Elapsed;
            public float Last;
            public float Span;
        }

        private static readonly List<Entry> Entries = new List<Entry>();
        private static readonly System.Windows.Forms.Timer Ticker;

        static UiMotion()
        {
            Ticker = new System.Windows.Forms.Timer();
            Ticker.Interval = 15;
            Ticker.Tick += delegate { Tick(); };
        }

        internal static void Animate(Control owner, string key, float from, float to,
            int duration, Action<float> apply)
        {
            if (owner == null || owner.IsDisposed || apply == null)
            {
                return;
            }

            if (duration <= 0 || !owner.Visible || !Enabled)
            {
                Stop(owner, key);
                apply(to);
                return;
            }

            Entry current = null;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Owner == owner && Entries[i].Key == key)
                {
                    current = Entries[i];
                    break;
                }
            }

            if (current != null)
            {
                if (Math.Abs(current.To - to) < 0.0001f)
                {
                    // The goal did not change. Keep the in-flight clock so a
                    // repeated hover/leave/capture event cannot restart a
                    // complete curve and visibly kick the control.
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
                    (int)Math.Round(duration * Math.Min(1f, remaining / span))));
                current.From = now;
                current.To = to;
                current.Duration = adjusted;
                current.Apply = apply;
                current.LastTick = Stopwatch.GetTimestamp();
                current.Elapsed = 0;
                current.Span = Math.Max(span, remaining);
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
                From = from,
                To = to,
                Duration = duration,
                Apply = apply,
                LastTick = Stopwatch.GetTimestamp(),
                Last = from,
                Span = Math.Max(0.0001f, Math.Abs(to - from))
            });
            if (!Ticker.Enabled)
            {
                Ticker.Start();
            }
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
            if (Entries.Count == 0)
            {
                Ticker.Stop();
            }
        }

        internal static bool Enabled
        {
            get
            {
                try
                {
                    return SystemInformation.UIEffectsEnabled;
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
            // Minimize/restore is the one place where the native DWM
            // transition is worth keeping: it is the animation that visibly
            // collapses the window into its taskbar button. The rest of the
            // launcher keeps transitions disabled to avoid a fade-in on open.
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

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
            ref int value, int size);

        internal static Color Blend(Color from, Color to, float amount)
        {
            float t = Math.Max(0f, Math.Min(1f, amount));
            return Color.FromArgb(
                (int)Math.Round(from.A + (to.A - from.A) * t),
                (int)Math.Round(from.R + (to.R - from.R) * t),
                (int)Math.Round(from.G + (to.G - from.G) * t),
                (int)Math.Round(from.B + (to.B - from.B) * t));
        }

        private static void Tick()
        {
            if (Entries.Count == 0)
            {
                Ticker.Stop();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            foreach (Entry entry in Entries.ToArray())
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
                // A busy UI may miss a frame. Bound the next step instead of
                // jumping several frames ahead as soon as painting resumes.
                entry.Elapsed += Math.Max(0, Math.Min(step, MaxFrameMilliseconds));
                float t = (float)Math.Min(1, entry.Elapsed / entry.Duration);
                bool finished = t >= 1f || !entry.Owner.Visible;
                if (finished) Entries.Remove(entry);
                float eased = t * t * (3f - 2f * t);
                entry.Last = finished ? entry.To : entry.From + (entry.To - entry.From) * eased;
                try
                {
                    entry.Apply(entry.Last);
                }
                catch
                {
                    Entries.Remove(entry);
                }
            }

            if (Entries.Count == 0)
            {
                Ticker.Stop();
            }
        }
    }
}
