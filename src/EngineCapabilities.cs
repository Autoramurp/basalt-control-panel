using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace BasaltLauncher
{
    /// <summary>
    /// Runtime capabilities that depend on the installed engine build rather
    /// than the model pack. The answer is cached per executable and only
    /// probed once, so opening the tuning page does not spawn a process every
    /// time.
    /// </summary>
    internal static class EngineCapabilities
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, bool> DmtpCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        internal static bool SupportsDmtp(string root)
        {
            string exe = string.IsNullOrWhiteSpace(root)
                ? null
                : Path.Combine(root, "bin", "basalt.exe");
            string key;
            try
            {
                string full = string.IsNullOrWhiteSpace(exe) ? "" : Path.GetFullPath(exe);
                key = full + "|" + (File.Exists(full)
                    ? File.GetLastWriteTimeUtc(full).Ticks.ToString()
                    : "0");
            }
            catch
            {
                return true;
            }
            lock (Gate)
            {
                bool cached;
                if (DmtpCache.TryGetValue(key, out cached)) return cached;
            }
            bool supported = ProbeDmtp(exe);
            lock (Gate)
            {
                DmtpCache[key] = supported;
            }
            return supported;
        }

        private static bool ProbeDmtp(string exe)
        {
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                // Without an installed engine the pack remains the only
                // signal; do not hide a valid option.
                return true;
            }
            try
            {
                var start = new ProcessStartInfo(exe, "--help")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var process = Process.Start(start))
                {
                    if (process == null) return true;
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(4000))
                    {
                        try { process.Kill(); } catch { }
                        return true;
                    }
                    string text = (stdout.Result ?? "") + "\n" + (stderr.Result ?? "");
                    if (text.Trim().Length == 0) return true;
                    return text.IndexOf("dmtp", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                // A failed probe is not evidence that the build lacks the
                // flag; fall back to the pack's own section.
                return true;
            }
        }
    }
}
