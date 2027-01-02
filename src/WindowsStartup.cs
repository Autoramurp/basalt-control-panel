using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace BasaltLauncher
{
    /// <summary>
    /// Abstraction over the per-user Windows Run registry key so unit tests can
    /// verify startup registration, path updates, and error handling without
    /// mutating the host machine's HKCU Run entries.
    /// </summary>
    internal interface IStartupRegistryStore
    {
        bool TryReadValue(string valueName, out string value, out string error);
        bool TryWriteValue(string valueName, string value, out string error);
        bool TryDeleteValue(string valueName, out string error);
    }

    internal sealed class WindowsRunRegistryStore : IStartupRegistryStore
    {
        internal const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public bool TryReadValue(string valueName, out string value, out string error)
        {
            value = null;
            error = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunSubKey, false))
                {
                    if (key == null) return true;
                    object raw = key.GetValue(valueName, null);
                    if (raw != null) value = Convert.ToString(raw);
                    return true;
                }
            }
            catch (SecurityException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (IOException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool TryWriteValue(string valueName, string value, out string error)
        {
            error = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunSubKey))
                {
                    if (key == null)
                    {
                        error = UiLanguage.T("无法打开当前用户启动项注册表键。",
                            "Could not open the current-user Run registry key.");
                        return false;
                    }
                    key.SetValue(valueName, value ?? "", RegistryValueKind.String);
                    return true;
                }
            }
            catch (SecurityException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (IOException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool TryDeleteValue(string valueName, out string error)
        {
            error = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunSubKey, true))
                {
                    if (key == null) return true;
                    key.DeleteValue(valueName, false);
                    return true;
                }
            }
            catch (SecurityException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (IOException ex)
            {
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// Manages per-user Windows login auto-start via
    /// HKCU\Software\Microsoft\Windows\CurrentVersion\Run (no UAC/admin rights
    /// required) and parses silent startup arguments (--minimized).
    /// </summary>
    internal static class WindowsStartup
    {
        internal const string RegistryValueName = "BasaltControlPanel";
        internal const string LaunchAtStartupPrefKey = "launch_at_startup";
        internal const string AutoStartServicePrefKey = "auto_start_service";
        internal const string MinimizedArgument = "--minimized";

        private static readonly IStartupRegistryStore DefaultStore = new WindowsRunRegistryStore();
        internal static IStartupRegistryStore StoreOverride;

        private static IStartupRegistryStore ActiveStore
        {
            get { return StoreOverride ?? DefaultStore; }
        }

        internal static bool HasMinimizedArgument(string[] args)
        {
            if (args == null || args.Length == 0) return false;
            for (int i = 0; i < args.Length; i++)
            {
                string token = (args[i] ?? "").Trim();
                if (string.Equals(token, MinimizedArgument, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(token, "/minimized", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal static string BuildCommandLine(string executablePath)
        {
            string normalized = NormalizeExecutablePath(executablePath);
            if (string.IsNullOrWhiteSpace(normalized)) return "";
            return "\"" + normalized + "\" " + MinimizedArgument;
        }

        internal static string NormalizeExecutablePath(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath)) return "";
            string trimmed = executablePath.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed)) return "";
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }
        }

        internal static string ExtractExecutableFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return "";
            string trimmed = command.Trim();
            if (trimmed[0] == '"')
            {
                int close = trimmed.IndexOf('"', 1);
                if (close > 1) return trimmed.Substring(1, close - 1).Trim();
                return trimmed.Trim('"');
            }
            int space = trimmed.IndexOf(' ');
            return space > 0 ? trimmed.Substring(0, space).Trim() : trimmed;
        }

        internal static bool CommandMatchesExecutable(string command, string expectedExecutablePath)
        {
            string parsed = NormalizeExecutablePath(ExtractExecutableFromCommand(command));
            if (string.IsNullOrWhiteSpace(parsed)) return false;
            string expected = NormalizeExecutablePath(expectedExecutablePath);
            if (string.IsNullOrWhiteSpace(expected)) return true;
            return string.Equals(parsed, expected, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool CommandHasMinimizedArg(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            string trimmed = command.Trim();
            int afterExe;
            if (trimmed[0] == '"')
            {
                int close = trimmed.IndexOf('"', 1);
                afterExe = close > 0 ? close + 1 : trimmed.Length;
            }
            else
            {
                int space = trimmed.IndexOf(' ');
                afterExe = space > 0 ? space : trimmed.Length;
            }
            if (afterExe >= trimmed.Length) return false;
            string tail = trimmed.Substring(afterExe);
            string[] tokens = tail.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return HasMinimizedArgument(tokens);
        }

        internal static bool ReadLaunchAtStartupPref()
        {
            return ReadBoolPref(LaunchAtStartupPrefKey);
        }

        internal static bool ReadAutoStartServicePref()
        {
            return ReadBoolPref(AutoStartServicePrefKey);
        }

        private static bool ReadBoolPref(string key)
        {
            try
            {
                string raw = (LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, key) ?? "").Trim();
                return raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Reads the effective startup state. When HKCU Run is readable it is
        /// authoritative; if registry access fails, falls back to the stored INI
        /// preference.
        /// </summary>
        internal static bool IsLaunchAtStartupEnabled(string executablePath)
        {
            string raw;
            string error;
            if (!ActiveStore.TryReadValue(RegistryValueName, out raw, out error))
            {
                return ReadLaunchAtStartupPref();
            }
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string extracted = ExtractExecutableFromCommand(raw);
            if (string.IsNullOrWhiteSpace(extracted)) return false;
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                if (CommandMatchesExecutable(raw, executablePath)) return true;
                // Also recognize a previous location of the same Basalt executable
                // so moving/upgrading a portable copy keeps the toggle honest.
                string currentName = Path.GetFileName(NormalizeExecutablePath(executablePath));
                string storedName = Path.GetFileName(NormalizeExecutablePath(extracted));
                if (!string.IsNullOrWhiteSpace(currentName) &&
                    string.Equals(currentName, storedName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                return false;
            }
            return true;
        }

        internal static bool TrySetLaunchAtStartup(bool enabled, string executablePath, out string error)
        {
            error = "";
            if (!enabled)
            {
                return ActiveStore.TryDeleteValue(RegistryValueName, out error);
            }

            string command = BuildCommandLine(executablePath);
            if (string.IsNullOrWhiteSpace(command))
            {
                error = UiLanguage.T("无法解析当前可执行文件路径。",
                    "Could not resolve the current executable path.");
                return false;
            }

            if (!ActiveStore.TryWriteValue(RegistryValueName, command, out error))
            {
                return false;
            }

            string verify;
            string readError;
            if (ActiveStore.TryReadValue(RegistryValueName, out verify, out readError) &&
                !string.Equals((verify ?? "").Trim(), command, StringComparison.OrdinalIgnoreCase))
            {
                error = UiLanguage.T("写入开机自启注册表项后校验不一致。",
                    "Startup registry entry verification failed after write.");
                return false;
            }
            return true;
        }

        /// <summary>
        /// If an existing HKCU Run entry for Basalt is present but points to an
        /// older executable path or lacks --minimized, refreshes it silently to
        /// the current executable path. Never resurrects a manually deleted key.
        /// </summary>
        internal static bool SyncRegisteredPathIfPresent(string executablePath)
        {
            string currentCommand;
            string readError;
            if (!ActiveStore.TryReadValue(RegistryValueName, out currentCommand, out readError) ||
                string.IsNullOrWhiteSpace(currentCommand))
            {
                return false;
            }
            string expected = BuildCommandLine(executablePath);
            if (string.IsNullOrWhiteSpace(expected)) return false;
            if (CommandMatchesExecutable(currentCommand, executablePath) &&
                CommandHasMinimizedArg(currentCommand))
            {
                return false;
            }
            string writeError;
            return ActiveStore.TryWriteValue(RegistryValueName, expected, out writeError);
        }
    }
}
