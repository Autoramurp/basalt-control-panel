using System;
using System.Collections.Generic;
using System.Globalization;

namespace BasaltLauncher
{
    /// <summary>
    /// User-selected interface zoom on top of the per-monitor DPI scale.
    /// Stored as a percentage so a hand-edited prefs file stays readable.
    /// </summary>
    internal static class UiZoom
    {
        internal const int DefaultPercent = 100;
        private static readonly int[] steps = { 80, 90, 100, 110, 125, 150 };
        private static int percent = DefaultPercent;

        internal static int Percent { get { return percent; } }
        internal static float Factor { get { return percent / 100f; } }
        internal static int[] Steps { get { return (int[])steps.Clone(); } }

        internal static bool IsStep(int value)
        {
            return Array.IndexOf(steps, value) >= 0;
        }

        internal static int Normalize(int value)
        {
            return IsStep(value) ? value : DefaultPercent;
        }

        internal static void Load()
        {
            percent = DefaultPercent;
            try
            {
                int value;
                if (int.TryParse(
                        LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, "ui_zoom").Trim(),
                        out value))
                {
                    percent = Normalize(value);
                }
            }
            catch
            {
                percent = DefaultPercent;
            }
        }

        internal static void Preview(int value)
        {
            percent = Normalize(value);
        }

        internal static void ApplyCommitted(int value)
        {
            percent = Normalize(value);
        }

        internal static bool Save(int value)
        {
            int normalized = Normalize(value);
            percent = normalized;
            try
            {
                return LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, new[]
                {
                    new KeyValuePair<string, string>("ui_zoom",
                        normalized.ToString(CultureInfo.InvariantCulture))
                });
            }
            catch
            {
                return false;
            }
        }
    }
}
