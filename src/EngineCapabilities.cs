using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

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
        private static readonly Dictionary<string, string> HelpCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> RetryAfter =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        [DllImport("kernel32.dll")]
        private static extern uint GetErrorMode();

        [DllImport("kernel32.dll")]
        private static extern uint SetErrorMode(uint mode);

        private static readonly object StartGate = new object();

        internal static Process StartProbe(ProcessStartInfo start)
        {
            var process = new Process { StartInfo = start };
            try
            {
                StartProbe(process);
                return process;
            }
            catch
            {
                process.Dispose();
                throw;
            }
        }

        internal static string LoaderError(int exitCode)
        {
            string reason;
            switch (unchecked((uint)exitCode))
            {
                case 0xC0000135: reason = "缺少依赖 DLL"; break;
                case 0xC000012F:
                case 0xC000007B: reason = "程序或 DLL 损坏或位数不匹配"; break;
                case 0xC0000139: reason = "DLL 版本不兼容，找不到入口点"; break;
                case 0xC0000142: reason = "DLL 初始化失败"; break;
                default: return null;
            }
            return reason + "（0x" + exitCode.ToString("X8") + "）。请通过配置向导修复运行环境。";
        }

        internal static void StartProbe(Process process)
        {
            // Windows inherits the process error mode at creation. Keep the
            // change local to Start, never the wait for help/version output.
            const uint SEM_FAILCRITICALERRORS = 1;
            lock (StartGate)
            {
                uint previous = GetErrorMode();
                SetErrorMode(previous | SEM_FAILCRITICALERRORS);
                try { process.Start(); }
                finally { SetErrorMode(previous); }
            }
        }

        internal static bool SupportsDmtp(string root)
        {
            string help = ReadHelp(root);
            return help == null || help.IndexOf("dmtp", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool SupportsFlag(string root, string flag)
        {
            string help = ReadHelp(root);
            return help != null && System.Text.RegularExpressions.Regex.IsMatch(help,
                @"(?m)^[ \t]*--" + System.Text.RegularExpressions.Regex.Escape(flag) + @"(?:\s|=|$)");
        }

        private static string ReadHelp(string root)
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
                return null;
            }
            lock (Gate)
            {
                string cached;
                if (HelpCache.TryGetValue(key, out cached)) return cached;
                DateTime retry;
                if (RetryAfter.TryGetValue(key, out retry) && retry > DateTime.UtcNow) return null;
            }
            string supported = ProbeHelp(root, exe);
            lock (Gate)
            {
                // Several controls query the same flags while opening one dialog.
                // Allow a retry after runtime repair without restarting the app.
                if (supported == null)
                    RetryAfter[key] = DateTime.UtcNow.AddSeconds(5);
                else
                {
                    RetryAfter.Remove(key);
                    HelpCache[key] = supported;
                }
            }
            return supported;
        }

        private static string ProbeHelp(string root, string exe)
        {
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                // Without an installed engine the pack remains the only
                // signal; do not hide a valid option.
                return null;
            }
            try
            {
                var start = new ProcessStartInfo(exe, "--help")
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                RuntimeEnvironment.SetLibraryPath(start, RuntimeEnvironment.Python(root));
                using (var process = StartProbe(start))
                {
                    if (process == null) return null;
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(4000))
                    {
                        try { process.Kill(); } catch { }
                        return null;
                    }
                    if (process.ExitCode != 0) return null;
                    string text = (stdout.Result ?? "") + "\n" + (stderr.Result ?? "");
                    if (text.Trim().Length == 0) return null;
                    return text;
                }
            }
            catch
            {
                // A failed probe is not evidence that the build lacks the
                // flag; fall back to the pack's own section.
                return null;
            }
        }
    }
}
