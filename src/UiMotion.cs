using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal static class UiMotion
    {
        private sealed class Entry
        {
            public Control Owner;
            public string Key;
            public float From;
            public float To;
            public int Duration;
            public Action<float> Apply;
            public Stopwatch Clock;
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

            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                if (Entries[i].Owner == owner && Entries[i].Key == key)
                {
                    Entries.RemoveAt(i);
                }
            }

            apply(from);
            if (duration <= 0 || Math.Abs(to - from) < 0.0001f)
            {
                apply(to);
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
                Clock = Stopwatch.StartNew()
            });
            if (!Ticker.Enabled)
            {
                Ticker.Start();
            }
        }

        internal static void FadeInPopup(Form form)
        {
            if (form == null)
            {
                return;
            }
            form.Opacity = 0;
            form.Shown += delegate
            {
                if (form.IsDisposed)
                {
                    return;
                }
                Animate(form, "popup-opacity", 0f, 1f, 150, delegate(float value)
                {
                    if (!form.IsDisposed)
                    {
                        form.Opacity = Math.Max(0.01f, Math.Min(1f, value));
                    }
                });
            };
        }

        internal static float EaseOutCubic(float t)
        {
            float inverse = 1f - Math.Max(0f, Math.Min(1f, t));
            return 1f - inverse * inverse * inverse;
        }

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

            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                Entry entry = Entries[i];
                if (entry.Owner == null || entry.Owner.IsDisposed)
                {
                    Entries.RemoveAt(i);
                    continue;
                }

                float raw = (float)entry.Clock.Elapsed.TotalMilliseconds / entry.Duration;
                float t = EaseOutCubic(raw);
                try
                {
                    entry.Apply(entry.From + (entry.To - entry.From) * t);
                }
                catch
                {
                    Entries.RemoveAt(i);
                    continue;
                }

                if (raw >= 1f)
                {
                    Entries.RemoveAt(i);
                }
            }

            if (Entries.Count == 0)
            {
                Ticker.Stop();
            }
        }
    }
}
