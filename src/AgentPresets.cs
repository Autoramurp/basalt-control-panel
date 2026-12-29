using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace BasaltLauncher
{
    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLinkCom
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
            int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
            int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName,
            [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    internal enum AgentPresetKind
    {
        DeepSeekHarness,
        Qoder,
        WorkBuddy
    }

    internal sealed class AgentPresetInfo
    {
        public bool Installed;
        public bool Ready;
        public bool HasBasalt;
        public string State;
        public string Detail;
    }

    internal sealed class AgentPresetOutcome
    {
        public bool Applied;
        public string Message;
    }

    /// <summary>
    /// Writes the small, user-owned configuration files for supported Agent
    /// clients. Paths are resolved from the current Windows user profile, so a
    /// different install location or user name does not change the target.
    /// </summary>
    internal static class AgentPresets
    {
        private static readonly Regex DshDefaultBlock = new Regex(
            @"(?m)^- id:\s*agent-default-model\s*$", RegexOptions.Compiled);

        private static readonly Regex DshEmptyProviders = new Regex(
            @"(?m)^([ \t]*)providers:\s*\{\}\s*$", RegexOptions.Compiled);

        private static readonly Regex DshBasaltProvider = new Regex(
            @"(?m)^(?<indent>[ \t]*)basalt(?:-qwen)?:\s*$", RegexOptions.Compiled);

        private static readonly Regex DshProvidersLine = new Regex(
            @"(?m)^(?<indent>[ \t]*)providers:\s*$", RegexOptions.Compiled);

        private static readonly Regex DshPiAiEntry = new Regex(
            @"(?m)^- id:[ \t]*llm-pi-ai[ \t]*(?:#[^\r\n]*)?\r?$", RegexOptions.Compiled);

        private static readonly Regex DshEmptyProvidersInItem = new Regex(
            @"(?m)^(?<indent>[ \t]*)providers:[ \t]*\{\s*\}[ \t]*(?:#[^\r\n]*)?\r?$",
            RegexOptions.Compiled);

        private static readonly Regex DshProvidersLineInItem = new Regex(
            @"(?m)^(?<indent>[ \t]*)providers:[ \t]*(?:#[^\r\n]*)?\r?$", RegexOptions.Compiled);

        private static readonly Regex DshConfigLine = new Regex(
            @"(?m)^(?<indent>[ \t]*)config:[ \t]*(?<inline>\{\s*\})?[ \t]*(?:#[^\r\n]*)?\r?$",
            RegexOptions.Compiled);

        private static readonly Regex DshEmptyTopLevelArray = new Regex(
            @"(?m)^[ \t]*\[[ \t]*\][ \t]*(?:#[^\r\n]*)?\r?$", RegexOptions.Compiled);

        private static string Home
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        }

        private static readonly object AppDiscoveryLock = new object();
        private static readonly Dictionary<string, KeyValuePair<string, DateTime>> AppDirectoryCache =
            new Dictionary<string, KeyValuePair<string, DateTime>>(StringComparer.OrdinalIgnoreCase);

        private static string DshHome
        {
            get
            {
                List<string> roots = DshHomeRoots();
                return roots.Count > 0 ? roots[0] : Path.Combine(Home, ".dsh");
            }
        }

        private static List<string> DshHomeRoots()
        {
            var roots = new List<string>();
            string configured = ExpandHomePath(Environment.GetEnvironmentVariable("DSH_HOME"));
            if (configured != null)
            {
                AddDistinctPath(roots, configured);
                return roots;
            }

            var candidates = new List<string>();
            AddDistinctPath(candidates, Path.Combine(Home, ".dsh"));
            AddDistinctPath(candidates, Path.Combine(Home, ".dsh-cc"));
            string install = FindKnownAppDirectory(false);
            if (install != null)
            {
                AddDistinctPath(candidates, install);
                AddDistinctPath(candidates, Path.Combine(install, ".dsh"));
                AddDistinctPath(candidates, Path.Combine(install, "data"));
            }
            AddDistinctPath(candidates, Path.Combine(Home, ".config", "dsh"));
            AddDistinctPath(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "dsh"));
            AddDistinctPath(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dsh"));

            string fallback = null;
            foreach (string candidate in candidates)
            {
                if (fallback == null && Directory.Exists(candidate) &&
                    Path.GetFileName(candidate).Equals(".dsh", StringComparison.OrdinalIgnoreCase))
                {
                    fallback = candidate;
                }
                if (LooksLikeDshHome(candidate))
                {
                    AddDistinctPath(roots, candidate);
                }
            }
            if (roots.Count == 0)
            {
                string standard = Path.Combine(Home, ".dsh");
                string legacy = Path.Combine(Home, ".dsh-cc");
                if (Directory.Exists(standard))
                {
                    roots.Add(standard);
                }
                else if (Directory.Exists(legacy))
                {
                    roots.Add(legacy);
                }
                else if (install != null)
                {
                    // A portable install without an existing profile keeps its
                    // data next to the program unless DSH_HOME says otherwise.
                    roots.Add(install);
                }
                else
                {
                    roots.Add(fallback ?? standard);
                }
            }
            return roots;
        }

        private static bool LooksLikeDshHome(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return false;
            }
            if (FindDshProfileConfig(directory) != null)
            {
                return true;
            }
            if (Directory.Exists(Path.Combine(directory, "profiles")))
            {
                return true;
            }
            return File.Exists(Path.Combine(directory, "cordis.patch.yml")) ||
                   File.Exists(Path.Combine(directory, "settings.yaml")) ||
                   File.Exists(Path.Combine(directory, ".credentials.yaml"));
        }

        private static void AddDistinctPath(List<string> paths, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            foreach (string existing in paths)
            {
                if (SamePath(existing, path))
                {
                    return;
                }
            }
            paths.Add(path);
        }

        internal static void ResetInstallDiscoveryCache()
        {
            lock (AppDiscoveryLock)
            {
                AppDirectoryCache.Clear();
            }
        }

        private static string NormalizeNameKey(string value)
        {
            return Regex.Replace((value ?? "").ToLowerInvariant(), "[^a-z0-9\\u4e00-\\u9fff]", "");
        }

        private static bool IsWidgetShortcutName(string name)
        {
            string lower = (name ?? "").ToLowerInvariant();
            return lower.Contains("挂件") || lower.Contains("积分") ||
                   lower.Contains("守护") || lower.Contains("widget") ||
                   lower.Contains("uninstall") || lower.Contains("卸载");
        }

        private static string FindKnownAppDirectory(bool workBuddy)
        {
            string key = workBuddy ? "workbuddy" : "dsh";
            lock (AppDiscoveryLock)
            {
                KeyValuePair<string, DateTime> cached;
                if (AppDirectoryCache.TryGetValue(key, out cached) &&
                    (DateTime.UtcNow - cached.Value) < TimeSpan.FromSeconds(20))
                {
                    return cached.Key.Length == 0 ? null : cached.Key;
                }
            }

            string found = workBuddy
                ? LocateAppDirectory(
                    "workbuddy",
                    new[] { "WorkBuddy.exe", "WorkBuddy AI.exe", "CodeBuddy.exe" },
                    new[] { "WorkBuddy", "WorkBuddy AI", "CodeBuddy" },
                    new[] { "WORKBUDDY_INSTALL_DIR", "WORKBUDDY_HOME", "WORKBUDDY_PATH", "CODEBUDDY_INSTALL_DIR" },
                    new[] { "workbuddy", "codebuddy" })
                : LocateAppDirectory(
                    "deepseekharness",
                    new[] { "DeepSeek Harness.exe", "DeepSeekHarness.exe", "dsh.exe" },
                    new[] { "DeepSeek Harness", "DeepSeekHarness" },
                    new[] { "DSH_INSTALL_DIR", "DSH_INSTALL", "DSH_PATH" },
                    new[] { "deepseekharness", "dsh" });

            lock (AppDiscoveryLock)
            {
                AppDirectoryCache[key] = new KeyValuePair<string, DateTime>(
                    found ?? "", DateTime.UtcNow);
            }
            return found;
        }

        private static string LocateAppDirectory(string registryKeyword, string[] exeNames,
            string[] shortcutNames, string[] installEnvironmentVariables, string[] folderKeywords)
        {
            foreach (string variable in installEnvironmentVariables)
            {
                string expanded = ExpandHomePath(Environment.GetEnvironmentVariable(variable));
                if (string.IsNullOrWhiteSpace(expanded))
                {
                    continue;
                }
                if (File.Exists(expanded) &&
                    (HasExpectedExecutableName(expanded, exeNames) ||
                     Regex.IsMatch(expanded, @"\.exe$", RegexOptions.IgnoreCase)))
                {
                    return Path.GetDirectoryName(expanded);
                }
                string file = FindExecutableInDirectory(expanded, exeNames, 1);
                if (file != null)
                {
                    return Path.GetDirectoryName(file);
                }
            }

            string running = FindRunningAppDirectory(exeNames);
            if (running != null)
            {
                return running;
            }

            string shortcutDir = FindShortcutAppDirectory(shortcutNames, exeNames);
            if (shortcutDir != null)
            {
                return shortcutDir;
            }

            string registryDir = FindRegistryAppDirectory(registryKeyword, exeNames, shortcutNames);
            if (registryDir != null)
            {
                return registryDir;
            }

            return ScanDrivesForAppDirectory(exeNames, folderKeywords);
        }

        private static bool HasExpectedExecutableName(string path, string[] exeNames)
        {
            string fileName = Path.GetFileName(path) ?? "";
            foreach (string exe in exeNames)
            {
                if (string.Equals(fileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FindExecutableInDirectory(string directory, string[] exeNames, int depth)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return null;
            }
            foreach (string exe in exeNames)
            {
                try
                {
                    string candidate = Path.Combine(directory, exe);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
            if (depth <= 0)
            {
                return null;
            }
            string[] children;
            try
            {
                children = Directory.GetDirectories(directory);
            }
            catch
            {
                return null;
            }
            int inspected = 0;
            foreach (string child in children)
            {
                if (inspected++ >= 24)
                {
                    break;
                }
                if (IsReparseOrSystemDirectory(child))
                {
                    continue;
                }
                string file = FindExecutableInDirectory(child, exeNames, depth - 1);
                if (file != null)
                {
                    return file;
                }
            }
            return null;
        }

        private static bool IsReparseOrSystemDirectory(string directory)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            catch
            {
                return true;
            }
            string name = (Path.GetFileName(directory) ?? "").ToLowerInvariant();
            return name == "node_modules" || name == ".git" || name == "$recycle.bin" ||
                   name == "system volume information" || name == "windows" ||
                   name == "winsxs" || name == "cache" || name == "temp" || name == "tmp";
        }

        private static string FindRunningAppDirectory(string[] exeNames)
        {
            string[] wanted = new string[exeNames.Length];
            for (int i = 0; i < exeNames.Length; i++)
            {
                wanted[i] = NormalizeNameKey(Path.GetFileNameWithoutExtension(exeNames[i]));
            }
            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    string processKey = NormalizeNameKey(process.ProcessName);
                    bool match = false;
                    foreach (string name in wanted)
                    {
                        if (processKey == name)
                        {
                            match = true;
                            break;
                        }
                    }
                    if (!match)
                    {
                        continue;
                    }
                    string file = process.MainModule == null ? null : process.MainModule.FileName;
                    if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                    {
                        return Path.GetDirectoryName(file);
                    }
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
            return null;
        }

        private static string ResolveShortcutTarget(string shortcut)
        {
            try
            {
                var link = (IShellLinkW)new ShellLinkCom();
                ((IPersistFile)link).Load(shortcut, 0);
                var buffer = new StringBuilder(1024);
                link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 4);
                string target = buffer.ToString();
                if (string.IsNullOrWhiteSpace(target))
                {
                    return null;
                }
                target = Environment.ExpandEnvironmentVariables(target.Trim());
                if (!Path.IsPathRooted(target))
                {
                    target = Path.Combine(Path.GetDirectoryName(shortcut) ?? "", target);
                }
                return target;
            }
            catch
            {
                return null;
            }
        }

        private static string FindShortcutAppDirectory(string[] shortcutNames, string[] exeNames)
        {
            List<string> files = EnumerateShortcutFiles();
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (string file in files)
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (IsWidgetShortcutName(name))
                    {
                        continue;
                    }
                    bool match = false;
                    foreach (string wanted in shortcutNames)
                    {
                        if (pass == 0
                            ? string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)
                            : name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = true;
                            break;
                        }
                    }
                    if (!match)
                    {
                        continue;
                    }
                    string target = ResolveShortcutTarget(file);
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                    {
                        continue;
                    }
                    if (exeNames != null && exeNames.Length > 0 &&
                        !HasExpectedExecutableName(target, exeNames))
                    {
                        continue;
                    }
                    string directory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                    {
                        return directory;
                    }
                }
            }
            return null;
        }

        private static List<string> EnumerateShortcutFiles()
        {
            var files = new List<string>();
            var recursiveRoots = new List<string>();
            AddRoot(recursiveRoots, Environment.GetFolderPath(Environment.SpecialFolder.StartMenu));
            AddRoot(recursiveRoots, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu));
            foreach (string root in recursiveRoots)
            {
                EnumerateShortcutFolder(root, files, true);
            }

            var directRoots = new List<string>();
            AddRoot(directRoots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddRoot(directRoots, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            AddRoot(directRoots, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));
            foreach (string root in directRoots)
            {
                EnumerateShortcutFolder(root, files, false);
            }
            return files;
        }

        /// <summary>
        /// Enumerates shortcuts one folder at a time so a single unreadable
        /// subfolder never discards the remaining Start Menu entries.
        /// </summary>
        private static void EnumerateShortcutFolder(string root, List<string> files, bool recursive)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                return;
            }
            var pending = new Stack<string>();
            pending.Push(root);
            int inspected = 0;
            while (pending.Count > 0 && inspected++ < 400)
            {
                string directory = pending.Pop();
                try
                {
                    files.AddRange(Directory.GetFiles(directory, "*.lnk", SearchOption.TopDirectoryOnly));
                }
                catch
                {
                }
                if (!recursive)
                {
                    continue;
                }
                try
                {
                    foreach (string child in Directory.GetDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                            {
                                pending.Push(child);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static string ParseDisplayIconPath(string icon)
        {
            if (string.IsNullOrWhiteSpace(icon))
            {
                return null;
            }
            string value = icon.Trim();
            if (value.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = value.IndexOf('"', 1);
                if (end > 1)
                {
                    value = value.Substring(1, end - 1);
                }
            }
            else
            {
                int comma = value.LastIndexOf(',');
                if (comma > 2)
                {
                    int number;
                    if (int.TryParse(value.Substring(comma + 1).Trim(), out number))
                    {
                        value = value.Substring(0, comma);
                    }
                }
            }
            try
            {
                value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            }
            catch
            {
                return null;
            }
            return File.Exists(value) ? value : null;
        }

        private static string FindRegistryAppDirectory(string registryKeyword, string[] exeNames,
            string[] shortcutNames)
        {
            RegistryKey[] hives = { Registry.CurrentUser, Registry.LocalMachine };
            var appPathNames = new List<string>();
            foreach (string exe in exeNames)
            {
                appPathNames.Add(exe);
            }
            foreach (string shortcut in shortcutNames)
            {
                appPathNames.Add(shortcut + ".exe");
            }

            foreach (RegistryKey hive in hives)
            {
                foreach (string name in appPathNames)
                {
                    try
                    {
                        using (RegistryKey key = hive.OpenSubKey(
                            @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name))
                        {
                            string path = key == null ? null : key.GetValue(null) as string;
                            if (!string.IsNullOrWhiteSpace(path))
                            {
                                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                                if (File.Exists(path))
                                {
                                    return Path.GetDirectoryName(path);
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            string keyword = NormalizeNameKey(registryKeyword);
            string[] uninstallPaths =
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (RegistryKey hive in hives)
            {
                foreach (string uninstallPath in uninstallPaths)
                {
                    try
                    {
                        using (RegistryKey baseKey = hive.OpenSubKey(uninstallPath))
                        {
                            if (baseKey == null)
                            {
                                continue;
                            }
                            foreach (string subName in baseKey.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey sub = baseKey.OpenSubKey(subName))
                                    {
                                        if (sub == null)
                                        {
                                            continue;
                                        }
                                        string display = Convert.ToString(sub.GetValue("DisplayName") ?? "");
                                        if (IsWidgetShortcutName(display) ||
                                            NormalizeNameKey(display).IndexOf(keyword, StringComparison.Ordinal) < 0)
                                        {
                                            continue;
                                        }
                                        string location = Convert.ToString(sub.GetValue("InstallLocation") ?? "");
                                        location = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
                                        if (Directory.Exists(location))
                                        {
                                            string file = FindExecutableInDirectory(location, exeNames, 1);
                                            if (file != null)
                                            {
                                                return Path.GetDirectoryName(file);
                                            }
                                        }
                                        string icon = ParseDisplayIconPath(Convert.ToString(sub.GetValue("DisplayIcon") ?? ""));
                                        if (icon != null &&
                                            (HasExpectedExecutableName(icon, exeNames) ||
                                             exeNames.Length == 0))
                                        {
                                            return Path.GetDirectoryName(icon);
                                        }
                                    }
                                }
                                catch
                                {
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }

        private static string ScanDrivesForAppDirectory(string[] exeNames, string[] folderKeywords)
        {
            var enqueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visits = new List<KeyValuePair<string, int>>();

            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    {
                        TryAddScanRoot(visits, enqueued, drive.RootDirectory.FullName, 0);
                    }
                }
            }
            catch
            {
            }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            TryAddScanRoot(visits, enqueued, Path.Combine(local, "Programs"), 0);
            TryAddScanRoot(visits, enqueued, local, 0);
            TryAddScanRoot(visits, enqueued, roaming, 0);
            TryAddScanRoot(visits, enqueued,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), 0);
            TryAddScanRoot(visits, enqueued,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), 0);

            int inspected = 0;
            var clock = Stopwatch.StartNew();
            int index = 0;
            while (index < visits.Count && inspected < 5000 && clock.ElapsedMilliseconds < 1600)
            {
                KeyValuePair<string, int> current = visits[index++];
                string dir = current.Key;
                int depth = current.Value;
                if (depth > 0 && IsReparseOrSystemDirectory(dir))
                {
                    continue;
                }
                string[] children;
                try
                {
                    children = Directory.GetDirectories(dir);
                }
                catch
                {
                    continue;
                }
                foreach (string child in children)
                {
                    inspected++;
                    if (inspected >= 5000 || clock.ElapsedMilliseconds >= 1600)
                    {
                        break;
                    }
                    if (IsReparseOrSystemDirectory(child))
                    {
                        continue;
                    }
                    string name = Path.GetFileName(child) ?? "";
                    string key = NormalizeNameKey(name);
                    string lower = name.ToLowerInvariant();
                    if (lower == "users" || lower == "windows" || lower == "programdata" ||
                        lower == "$recycle.bin" || lower == "system volume information")
                    {
                        continue;
                    }
                    bool keywordMatch = false;
                    foreach (string keyword in folderKeywords)
                    {
                        if (key.Contains(keyword))
                        {
                            keywordMatch = true;
                            break;
                        }
                    }
                    if (keywordMatch)
                    {
                        string file = FindExecutableInDirectory(child, exeNames, 0);
                        if (file != null)
                        {
                            return Path.GetDirectoryName(file);
                        }
                    }
                    if (depth < 2)
                    {
                        TryAddScanRoot(visits, enqueued, child, depth + 1);
                    }
                }
            }
            return null;
        }

        private static void TryAddScanRoot(List<KeyValuePair<string, int>> visits,
            HashSet<string> enqueued, string directory, int depth)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }
            if (enqueued.Add(directory))
            {
                visits.Add(new KeyValuePair<string, int>(directory, depth));
            }
        }

        private static string ExpandHomePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            string value = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim('\''));
            if (value.Length == 0)
            {
                return null;
            }
            if (value == "~")
            {
                return Home;
            }
            if (value.StartsWith("~\\", StringComparison.Ordinal) ||
                value.StartsWith("~/", StringComparison.Ordinal))
            {
                value = Path.Combine(Home, value.Substring(2));
            }
            try
            {
                if (!Path.IsPathRooted(value))
                {
                    value = Path.Combine(Home, value);
                }
                return Path.GetFullPath(value);
            }
            catch
            {
                return value;
            }
        }

        internal static string DisplayName(AgentPresetKind kind)
        {
            switch (kind)
            {
                case AgentPresetKind.DeepSeekHarness: return "DeepSeek Harness";
                case AgentPresetKind.Qoder: return "Qoder";
                default: return "WorkBuddy";
            }
        }

        internal static AgentPresetInfo Inspect(AgentPresetKind kind)
        {
            var info = new AgentPresetInfo();
            switch (kind)
            {
                case AgentPresetKind.DeepSeekHarness:
                {
                    List<string> configs = FindDshConfigTargets();
                    info.Installed = Directory.Exists(DshHome) ||
                                     FindKnownAppDirectory(false) != null ||
                                     FindShortcut("DeepSeek Harness") != null;
                    bool hasBasalt;
                    bool providerReady;
                    bool isDefault;
                    InspectDshConfigs(configs, out hasBasalt, out providerReady, out isDefault);
                    info.HasBasalt = hasBasalt;
                    info.Ready = providerReady;
                    info.State = info.Ready ? "已配置" : (info.HasBasalt ? "待更新" : "未配置");
                    info.Detail = info.Ready
                        ? (isDefault ? "已指向本机 Basalt" : "已接入本机 Basalt（非默认模型）")
                        : (info.HasBasalt ? "Basalt 配置端口待更新" : "尚未写入 Basalt 配置");
                    break;
                }
                case AgentPresetKind.Qoder:
                {
                    info.Installed = Directory.Exists(Path.Combine(Home, ".qoder")) ||
                                     FindShortcut("Qoder") != null;
                    info.Ready = info.Installed;
                    info.State = info.Installed ? "已安装" : "未安装";
                    info.Detail = info.Installed ? "打开并复制配置" : "请先安装软件";
                    break;
                }
                default:
                {
                    info.Installed = WorkBuddyInstalled();
                    bool hasBasalt = false;
                    bool ready = false;
                    foreach (string file in FindWorkBuddyConfigFiles())
                    {
                        bool fileHasBasalt;
                        if (IsWorkBuddyConfigured(file, out fileHasBasalt))
                        {
                            ready = true;
                        }
                        hasBasalt |= fileHasBasalt;
                    }
                    info.Ready = ready;
                    info.HasBasalt = hasBasalt;
                    info.State = info.Ready ? "已配置" : (info.HasBasalt ? "待更新" : "未配置");
                    info.Detail = info.Ready
                        ? "已指向本机 Basalt"
                        : (info.HasBasalt ? "Basalt 模型端口待更新" : "尚未写入 Basalt 模型");
                    break;
                }
            }
            return info;
        }

        internal static AgentPresetOutcome Configure(
            AgentPresetKind kind, string baseUrl, string apiKey, string model,
            long contextWindow = 0, string architecture = null)
        {
            try
            {
                model = NormalizeModelForAgent(model);
                switch (kind)
                {
                    case AgentPresetKind.DeepSeekHarness:
                        return ConfigureDsh(baseUrl, apiKey, model, contextWindow, architecture);
                    case AgentPresetKind.WorkBuddy:
                        return ConfigureWorkBuddy(baseUrl, apiKey, model, architecture);
                    default:
                        return PrepareQoder(baseUrl, apiKey, model);
                }
            }
            catch (Exception ex)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "配置失败：" + ex.Message
                };
            }
        }

        internal static AgentPresetOutcome Undo(AgentPresetKind kind)
        {
            try
            {
                switch (kind)
                {
                    case AgentPresetKind.DeepSeekHarness:
                        return UndoDsh();
                    case AgentPresetKind.WorkBuddy:
                        return UndoWorkBuddy();
                    default:
                        return new AgentPresetOutcome
                        {
                            Applied = false,
                            Message = "Qoder 不支持一键取消接入。"
                        };
                }
            }
            catch (Exception ex)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "取消接入失败：" + ex.Message
                };
            }
        }

        internal static bool IsBasaltServiceReachable()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var task = client.ConnectAsync("127.0.0.1", ServerEndpoint.Port);
                    if (!task.Wait(260))
                    {
                        return false;
                    }
                    return client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Keeps existing Agent configs usable when the console has to move to
        /// another port. Only local loopback URLs in the pool are rewritten;
        /// unrelated provider URLs are left untouched.
        /// </summary>
        internal static void Retarget(int oldPort, int newPort)
        {
            if (oldPort == newPort ||
                oldPort < 1 || oldPort > 65535 ||
                (!ServerEndpoint.InPool(newPort) && newPort != ServerEndpoint.FixedPort) || newPort <= 0)
            {
                return;
            }

            foreach (string dshConfig in FindDshConfigTargets())
            {
                RetargetFile(dshConfig, oldPort, newPort);
            }
            foreach (string workBuddyConfig in FindWorkBuddyConfigFiles())
            {
                RetargetWorkBuddy(workBuddyConfig, oldPort, newPort);
            }
        }

        private const string ManagedByConsole = "_basaltConsoleManaged";

        private static bool ManagedModel(Dictionary<string, object> entry)
        {
            object flag;
            return entry != null && entry.TryGetValue(ManagedByConsole, out flag) && Equals(flag, true);
        }

        private static void RetargetWorkBuddy(string file, int oldPort, int newPort)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
            try
            {
                var serializer = new JavaScriptSerializer();
                string original = File.ReadAllText(file);
                var models = serializer.DeserializeObject(original) as IList;
                if (models == null) return;
                bool changed = false;
                foreach (object item in models)
                {
                    var entry = item as Dictionary<string, object>;
                    if (!ManagedModel(entry) || !entry.ContainsKey("url")) continue;
                    string url = Convert.ToString(entry["url"]);
                    if (!Regex.IsMatch(url, @"(?i)^http://(?:127\.0\.0\.1|localhost):" + oldPort + @"/v1/?$")) continue;
                    entry["url"] = url.Replace(":" + oldPort + "/", ":" + newPort + "/");
                    changed = true;
                }
                if (changed) WriteRetargeted(file, original, serializer.Serialize(models));
            }
            catch { /* Optional integrations must not block startup. */ }
        }

        private static void WriteRetargeted(string file, string original, string updated)
        {
            if (original == updated || File.ReadAllText(file) != original) return;
            Backup(file);
            LauncherConfig.Write(file, updated);
        }

        private static void RetargetFile(string file, int oldPort, int newPort)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
            try
            {
                string original = File.ReadAllText(file);
                MatchCollection matches = DshBasaltProvider.Matches(original);
                if (matches.Count != 1) return;
                Match provider = matches[0];
                string block = GetDshProviderBlock(original);
                string field = provider.Groups["indent"].Value + "  ";
                if (!Regex.IsMatch(block, "(?m)^" + field + @"apiKeyEnv:[ \t]*BASALT_API_KEY[ \t]*\r?$")) return;
                var url = new Regex("(?im)^" + field +
                    @"baseURL:[ \t]*[""']?http://(?:127\.0\.0\.1|localhost):(?<port>" + oldPort +
                    @")/v1/?[""']?[ \t]*(?:#.*)?\r?$");
                Match match = url.Match(block);
                if (!match.Success || match.NextMatch().Success) return;
                Group port = match.Groups["port"];
                int index = provider.Index + port.Index;
                WriteRetargeted(file, original, original.Remove(index, port.Length).Insert(index, newPort.ToString()));
            }
            catch { /* Leave malformed or concurrently edited files alone. */ }
        }

        private static AgentPresetOutcome ConfigureDsh(string baseUrl, string apiKey,
            string model, long contextWindow, string architecture = null)
        {
            List<string> configs = FindDshConfigTargets();
            if (configs.Count == 0)
            {
                if (!Directory.Exists(DshHome) &&
                    FindKnownAppDirectory(false) == null &&
                    FindShortcut("DeepSeek Harness") == null)
                {
                    return NotInstalled("DeepSeek Harness");
                }
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "DeepSeek Harness 还没生成配置，请先启动一次软件再试。"
                };
            }

            string dshModel = model ?? "";
            var updates = new List<KeyValuePair<string, string>>();
            var credentialRoots = new List<string>();
            foreach (string config in configs)
            {
                string original = File.ReadAllText(config);
                string updated = PatchDshProvider(original, baseUrl, dshModel, contextWindow, architecture);
                updated = PatchDshDefaultModelCore(updated, dshModel, architecture);
                if (!Regex.IsMatch(updated, @"(?m)^\s*basalt-qwen:\s*$"))
                {
                    return new AgentPresetOutcome
                    {
                        Applied = false,
                        Message = "DeepSeek Harness 的 providers 配置无法自动写入，请先在软件里确认模型提供方配置。"
                    };
                }
                updates.Add(new KeyValuePair<string, string>(config, updated));
                AddDistinctPath(credentialRoots, DshRootForConfig(config));
            }
            foreach (KeyValuePair<string, string> update in updates)
            {
                Backup(update.Key);
                WriteUtf8(update.Key, update.Value);
            }
            foreach (string credentialRoot in credentialRoots)
            {
                EnsureDshCredential(apiKey, credentialRoot);
            }

            return new AgentPresetOutcome
            {
                Applied = true,
                Message = "DeepSeek Harness 已配置：图片识别、思考已开启，默认思考等级为 " +
                    DefaultReasoningEffort(model, architecture) + "；重启软件后生效。"
            };
        }

        private static AgentPresetOutcome ConfigureWorkBuddy(string baseUrl, string apiKey, string model,
            string architecture = null)
        {
            List<string> files = FindWorkBuddyConfigFiles();
            if (files.Count == 0)
            {
                List<string> roots = FindWorkBuddyCreateRoots();
                if (roots.Count == 0)
                {
                    if (!WorkBuddyInstalled())
                    {
                        return NotInstalled("WorkBuddy");
                    }
                    return new AgentPresetOutcome
                    {
                        Applied = false,
                        Message = "WorkBuddy 还没生成配置，请先启动一次软件再试。"
                    };
                }
                foreach (string root in roots)
                {
                    files.Add(Path.Combine(root, "models.json"));
                }
            }

            var serializer = new JavaScriptSerializer();
            var updates = new List<KeyValuePair<string, string>>();
            foreach (string file in files)
            {
                string original = File.Exists(file) ? File.ReadAllText(file) : null;
                string updated;
                string error;
                if (!TryBuildWorkBuddyConfig(serializer, original, baseUrl, apiKey, model,
                        out updated, out error, architecture))
                {
                    return new AgentPresetOutcome { Applied = false, Message = error };
                }
                updates.Add(new KeyValuePair<string, string>(file, updated));
            }
            foreach (KeyValuePair<string, string> update in updates)
            {
                string directory = Path.GetDirectoryName(update.Key);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                if (File.Exists(update.Key))
                {
                    Backup(update.Key);
                }
                WriteUtf8(update.Key, update.Value);
            }

            return new AgentPresetOutcome
            {
                Applied = true,
                Message = "WorkBuddy 已配置：图片识别、思考已开启，默认思考等级为 " +
                    DefaultReasoningEffort(model, architecture) + "；重启软件后生效。"
            };
        }

        private static bool TryBuildWorkBuddyConfig(JavaScriptSerializer serializer, string original,
            string baseUrl, string apiKey, string model, out string updated, out string error)
        {
            return TryBuildWorkBuddyConfig(serializer, original, baseUrl, apiKey, model,
                out updated, out error, null);
        }

        private static bool TryBuildWorkBuddyConfig(JavaScriptSerializer serializer, string original,
            string baseUrl, string apiKey, string model, out string updated, out string error,
            string architecture)
        {
            updated = null;
            error = null;
            var models = new ArrayList();
            if (original != null)
            {
                object parsed = serializer.DeserializeObject(original);
                IList parsedList = parsed as IList;
                if (parsedList == null)
                {
                    error = "WorkBuddy 配置格式异常，未修改原文件。";
                    return false;
                }
                foreach (object item in parsedList)
                {
                    models.Add(item);
                }
            }

            Dictionary<string, object> target = null;
            Dictionary<string, object> basaltSameId = null;
            foreach (object item in models)
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null) continue;
                if (ManagedModel(entry))
                {
                    target = entry;
                    continue;
                }
                if (entry.ContainsKey("id") &&
                    string.Equals(Convert.ToString(entry["id"]), model, StringComparison.OrdinalIgnoreCase))
                {
                    string entryUrl = entry.ContainsKey("url") ? Convert.ToString(entry["url"]) : "";
                    if (IsBasaltUrl(entryUrl))
                    {
                        if (basaltSameId == null) basaltSameId = entry;
                    }
                    else
                    {
                        error = "WorkBuddy 中已有同名模型，无法确认归属。已保留原配置，请手动配置。";
                        return false;
                    }
                }
            }
            if (target == null)
            {
                target = basaltSameId;
            }
            if (target == null)
            {
                target = new Dictionary<string, object>();
                models.Add(target);
            }
            target[ManagedByConsole] = true;
            target["id"] = model;
            target["name"] = model;
            target["vendor"] = "Custom";
            target["url"] = baseUrl;
            target["apiKey"] = apiKey;
            target["supportsToolCall"] = true;
            target["supportsImages"] = true;
            target["supportsReasoning"] = true;
            target["useCustomProtocol"] = false;

            var reasoning = new Dictionary<string, object>();
            reasoning["defaultEffort"] = DefaultReasoningEffort(model, architecture);
            reasoning["supportedEfforts"] = new ArrayList(ReasoningEfforts(model, architecture));
            reasoning["canDisableThinking"] = false;
            target["reasoning"] = reasoning;
            target["maxInputTokens"] = 524000;
            target["maxOutputTokens"] = 65536;

            updated = serializer.Serialize(models);
            return true;
        }

        private static AgentPresetOutcome PrepareQoder(string baseUrl, string apiKey, string model)
        {
            if (!Directory.Exists(Path.Combine(Home, ".qoder")) &&
                FindShortcut("Qoder") == null)
            {
                return NotInstalled("Qoder");
            }

            string payload = "Base URL: " + baseUrl + Environment.NewLine +
                             "API Key: " + apiKey + Environment.NewLine +
                             "Model ID: " + model;
            bool copied = false;
            try
            {
                System.Windows.Forms.Clipboard.SetText(payload);
                copied = true;
            }
            catch
            {
            }

            bool opened = false;
            try
            {
                opened = OpenShortcut("Qoder");
            }
            catch
            {
            }

            string message;
            if (copied && opened)
            {
                message = "已复制配置并打开 Qoder，请在「设置 → 模型 → 添加模型」中粘贴。";
            }
            else if (copied)
            {
                message = "已复制配置；请打开 Qoder 的「设置 → 模型 → 添加模型」粘贴。";
            }
            else if (opened)
            {
                message = "已打开 Qoder；请到「设置 → 模型 → 添加模型」填写当前接口。";
            }
            else
            {
                message = "请打开 Qoder 的「设置 → 模型 → 添加模型」填写当前接口。";
            }

            return new AgentPresetOutcome { Applied = false, Message = message };
        }

        private static AgentPresetOutcome NotInstalled(string name)
        {
            return new AgentPresetOutcome
            {
                Applied = false,
                Message = "未检测到 " + name + "，请先安装软件后再试。"
            };
        }

        private static string FindDshConfig()
        {
            List<string> targets = FindDshConfigTargets();
            return targets.Count > 0 ? targets[0] : null;
        }

        private static List<string> FindDshConfigTargets()
        {
            var targets = new List<string>();
            foreach (string root in DshHomeRoots())
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                string profile = FindDshProfileConfig(root);
                if (profile != null)
                {
                    AddDistinctPath(targets, profile);
                }

                string homePatch = Path.Combine(root, "cordis.patch.yml");
                if (File.Exists(homePatch) &&
                    (profile == null || !SamePath(profile, homePatch)) &&
                    (profile == null || DshPatchTouchesModels(SafeRead(homePatch))))
                {
                    AddDistinctPath(targets, homePatch);
                }

                if (profile == null && !File.Exists(homePatch))
                {
                    string settings = Path.Combine(root, "settings.yaml");
                    if (File.Exists(settings))
                    {
                        AddDistinctPath(targets, settings);
                    }
                }
            }
            return targets;
        }

        private static string DshRootForConfig(string config)
        {
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(config));
                string parent = string.IsNullOrEmpty(directory) ? null : Path.GetDirectoryName(directory);
                if (!string.IsNullOrEmpty(parent) &&
                    string.Equals(Path.GetFileName(parent), "profiles", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetDirectoryName(parent);
                }
                return directory;
            }
            catch
            {
                return DshHome;
            }
        }

        private static string FindDshProfileConfig(string root)
        {
            foreach (string preferred in new[] { "desktop", "web", "headless" })
            {
                string path = Path.Combine(root, "profiles", preferred, "cordis.patch.yml");
                if (File.Exists(path))
                {
                    return path;
                }
            }
            string profiles = Path.Combine(root, "profiles");
            if (Directory.Exists(profiles))
            {
                try
                {
                    string[] dirs = Directory.GetDirectories(profiles);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    foreach (string dir in dirs)
                    {
                        string path = Path.Combine(dir, "cordis.patch.yml");
                        if (File.Exists(path))
                        {
                            return path;
                        }
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static bool DshPatchTouchesModels(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            return Regex.IsMatch(text, @"(?m)^\s*-\s*id:\s*llm-pi-ai\s*(?:#.*)?$") ||
                   Regex.IsMatch(text, @"(?m)^\s*-\s*id:\s*agent-default-model\s*(?:#.*)?$") ||
                   Regex.IsMatch(text, @"(?m)^\s*basalt(?:-qwen)?:\s*$") ||
                   Regex.IsMatch(text, @"(?m)^\s*llm-pi-ai:\s*$");
        }

        private static string SafeRead(string file)
        {
            try
            {
                return File.ReadAllText(file);
            }
            catch
            {
                return "";
            }
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool WorkBuddyInstalled()
        {
            return Directory.Exists(Path.Combine(Home, ".workbuddy")) ||
                   Directory.Exists(Path.Combine(Home, ".workbuddy-ai")) ||
                   FindWorkBuddyConfigFiles().Count > 0 ||
                   FindKnownAppDirectory(true) != null ||
                   FindShortcut("WorkBuddy", "WorkBuddy AI", "CodeBuddy") != null;
        }

        private static List<string> FindWorkBuddyCreateRoots()
        {
            var roots = new List<string>();
            foreach (string name in new[] { ".workbuddy", ".workbuddy-ai" })
            {
                string root = Path.Combine(Home, name);
                if (Directory.Exists(root))
                {
                    AddDistinctPath(roots, root);
                }
            }
            foreach (string variable in new[]
            {
                "WORKBUDDY_HOME", "WORKBUDDY_DATA_DIR", "WORKBUDDY_CONFIG_DIR", "CODEBUDDY_HOME"
            })
            {
                string expanded = ExpandHomePath(Environment.GetEnvironmentVariable(variable));
                if (expanded != null && Directory.Exists(expanded))
                {
                    AddDistinctPath(roots, expanded);
                }
            }
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string baseDir in new[] { roaming, local })
            {
                if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
                {
                    continue;
                }
                foreach (string name in new[] { "WorkBuddy", "CodeBuddy", "workbuddy", "codebuddy" })
                {
                    string candidate = Path.Combine(baseDir, name);
                    if (Directory.Exists(candidate))
                    {
                        AddDistinctPath(roots, candidate);
                    }
                }
            }
            return roots;
        }

        private static List<string> FindWorkBuddyConfigFiles()
        {
            List<string> files = FindWorkBuddyConfigFiles(Home);
            string install = FindKnownAppDirectory(true);
            var candidates = new List<string>();

            foreach (string variable in new[]
            {
                "WORKBUDDY_HOME", "WORKBUDDY_DATA_DIR", "WORKBUDDY_CONFIG_DIR", "CODEBUDDY_HOME"
            })
            {
                string expanded = ExpandHomePath(Environment.GetEnvironmentVariable(variable));
                if (expanded != null)
                {
                    AddWorkBuddySearchDir(candidates, expanded);
                }
            }

            string[] homePatterns = { ".workbuddy*", ".codebuddy*" };
            foreach (string pattern in homePatterns)
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(Home, pattern))
                    {
                        AddWorkBuddySearchDir(candidates, dir);
                    }
                }
                catch
                {
                }
            }

            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string baseDir in new[] { roaming, local })
            {
                if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
                {
                    continue;
                }
                try
                {
                    foreach (string dir in Directory.GetDirectories(baseDir))
                    {
                        string key = NormalizeNameKey(Path.GetFileName(dir));
                        if (key.Equals("workbuddy", StringComparison.Ordinal) ||
                            key.Equals("workbuddyai", StringComparison.Ordinal) ||
                            key.Equals("codebuddy", StringComparison.Ordinal) ||
                            key.Equals("codebuddycn", StringComparison.Ordinal))
                        {
                            AddWorkBuddySearchDir(candidates, dir);
                        }
                    }
                }
                catch
                {
                }
            }

            if (!string.IsNullOrWhiteSpace(install))
            {
                AddWorkBuddySearchDir(candidates, install);
            }

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && IsWorkBuddyArrayFile(candidate))
                {
                    AddDistinctPath(files, candidate);
                }
            }
            return files;
        }

        /// <summary>
        /// Adds models.json directly under a discovered app data root and in
        /// a couple of conventional one-level subfolders, without walking the
        /// whole installation tree.
        /// </summary>
        private static void AddWorkBuddySearchDir(List<string> candidates, string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }
            string[] direct =
            {
                Path.Combine(directory, "models.json"),
                Path.Combine(directory, "data", "models.json"),
                Path.Combine(directory, "config", "models.json"),
                Path.Combine(directory, "configs", "models.json"),
                Path.Combine(directory, "userData", "models.json")
            };
            foreach (string file in direct)
            {
                AddDistinctPath(candidates, file);
            }
            try
            {
                int inspected = 0;
                foreach (string child in Directory.GetDirectories(directory))
                {
                    if (inspected++ >= 12)
                    {
                        break;
                    }
                    string name = (Path.GetFileName(child) ?? "").ToLowerInvariant();
                    if (name == "node_modules" || name == "resources" || name == "locales" ||
                        name == "cache" || name == "logs" || name == "versions")
                    {
                        continue;
                    }
                    AddDistinctPath(candidates, Path.Combine(child, "models.json"));
                }
            }
            catch
            {
            }
        }

        internal static List<string> FindWorkBuddyConfigFiles(string home)
        {
            var files = new List<string>();
            foreach (string name in new[] { ".workbuddy", ".workbuddy-ai" })
            {
                string file = Path.Combine(home, name, "models.json");
                if (File.Exists(file))
                {
                    files.Add(file);
                }
            }
            if (files.Count == 0)
            {
                string compatibility = Path.Combine(home, ".codebuddy", "models.json");
                if (File.Exists(compatibility) && IsWorkBuddyArrayFile(compatibility))
                {
                    files.Add(compatibility);
                }
            }
            return files;
        }

        private static bool IsWorkBuddyArrayFile(string file)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(
                    File.ReadAllText(file)) is IList;
            }
            catch
            {
                return false;
            }
        }

        private static string PatchDshDefaultModel(string text, string model)
        {
            return PatchDshDefaultModelCore(text, model, null);
        }

        private static string PatchDshDefaultModelCore(string text, string model, string architecture)
        {
            string normalized = (text ?? "").Replace("\r\n", "\n");
            string block = "- id: agent-default-model\n" +
                           "  name: \"@deepseek-ai/dsh-agent-default-model\"\n" +
                           "  config:\n" +
                           "    provider: basalt-qwen\n" +
                           "    model: " + YamlScalar(model) + "\n" +
                           "    reasoningEffort: " + DefaultReasoningEffort(model, architecture);

            Match match = DshDefaultBlock.Match(normalized);
            if (!match.Success)
            {
                Match emptyArray = DshEmptyTopLevelArray.Match(normalized);
                if (emptyArray.Success)
                {
                    string before = normalized.Substring(0, emptyArray.Index);
                    string after = normalized.Substring(emptyArray.Index + emptyArray.Length);
                    if (after.StartsWith("\n", StringComparison.Ordinal))
                    {
                        return before + block + after;
                    }
                    return before + block + (after.Length > 0 ? "\n" + after : "\n");
                }
                return normalized.TrimEnd('\n') + "\n" + block + "\n";
            }

            int start = match.Index;
            int end = normalized.IndexOf("\n- id:", start + 1, StringComparison.Ordinal);
            string prefix = normalized.Substring(0, start);
            string suffix = end >= 0 ? normalized.Substring(end) : "\n";
            if (!suffix.StartsWith("\n", StringComparison.Ordinal))
            {
                suffix = "\n" + suffix;
            }
            return prefix + block + suffix;
        }

        internal static string PatchDshProvider(string text, string baseUrl, string model,
            long contextWindow)
        {
            return PatchDshProvider(text, baseUrl, model, contextWindow, null);
        }

        internal static string PatchDshProvider(string text, string baseUrl, string model,
            long contextWindow, string architecture)
        {
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            text = NormalizeDshProviderLayout(text);
            Match provider = DshBasaltProvider.Match(text);
            if (provider.Success)
            {
                int start = provider.Index;
                int indent = provider.Groups["indent"].Length;
                int end = FindDshYamlBlockEnd(text, start, indent);
                string parent = indent >= 2
                    ? provider.Groups["indent"].Value.Substring(0, indent - 2)
                    : "";
                string replacement = BuildDshProviderBlock(parent, baseUrl, model, contextWindow, architecture);
                return text.Substring(0, start) + replacement +
                       (end < text.Length ? "\n" : "") + text.Substring(end);
            }

            Match entry = DshPiAiEntry.Match(text);
            if (entry.Success)
            {
                int entryStart = entry.Index;
                int entryEnd = FindDshYamlBlockEnd(text, entryStart, 0);
                string segment = text.Substring(entryStart, entryEnd - entryStart);

                Match emptyProviders = DshEmptyProvidersInItem.Match(segment);
                if (emptyProviders.Success)
                {
                    int lineEnd = segment.IndexOf('\n', emptyProviders.Index);
                    if (lineEnd < 0) lineEnd = segment.Length;
                    string indent = emptyProviders.Groups["indent"].Value;
                    string replacement = indent + "providers:\n" +
                                         BuildDshProviderBlock(indent, baseUrl, model, contextWindow, architecture);
                    string newSegment = segment.Substring(0, emptyProviders.Index) +
                                        replacement + segment.Substring(lineEnd);
                    return text.Substring(0, entryStart) + newSegment + text.Substring(entryEnd);
                }

                Match providersLine = DshProvidersLineInItem.Match(segment);
                if (providersLine.Success)
                {
                    int lineEnd = segment.IndexOf('\n', providersLine.Index);
                    if (lineEnd < 0) lineEnd = segment.Length;
                    string indent = providersLine.Groups["indent"].Value;
                    string block = BuildDshProviderBlock(indent, baseUrl, model, contextWindow, architecture);
                    string newSegment = segment.Substring(0, lineEnd) + "\n" + block +
                                        segment.Substring(lineEnd);
                    return text.Substring(0, entryStart) + newSegment + text.Substring(entryEnd);
                }

                Match configLine = DshConfigLine.Match(segment);
                if (configLine.Success)
                {
                    int lineEnd = segment.IndexOf('\n', configLine.Index);
                    if (lineEnd < 0) lineEnd = segment.Length;
                    string indent = configLine.Groups["indent"].Value;
                    string replacement = indent + "config:\n" +
                                         indent + "  providers:\n" +
                                         BuildDshProviderBlock(indent + "  ", baseUrl, model, contextWindow, architecture);
                    string newSegment = segment.Substring(0, configLine.Index) +
                                        replacement + segment.Substring(lineEnd);
                    return text.Substring(0, entryStart) + newSegment + text.Substring(entryEnd);
                }

                // The llm-pi-ai entry exists but has no config/providers fields yet.
                string childIndent = "  ";
                int firstNewline = segment.IndexOf('\n');
                if (firstNewline >= 0)
                {
                    Match child = Regex.Match(segment.Substring(firstNewline + 1),
                        @"(?m)^([ \t]+)\S");
                    if (child.Success)
                    {
                        childIndent = child.Groups[1].Value;
                    }
                }
                string added = childIndent + "config:\n" +
                               childIndent + "  providers:\n" +
                               BuildDshProviderBlock(childIndent + "  ", baseUrl, model, contextWindow, architecture);
                string rebuilt = segment.TrimEnd('\n') + "\n" + added + "\n";
                return text.Substring(0, entryStart) + rebuilt + text.Substring(entryEnd);
            }

            bool topLevelList = Regex.IsMatch(text, @"(?m)^-[ \t]");
            if (!topLevelList)
            {
                Match empty = DshEmptyProviders.Match(text);
                if (empty.Success)
                {
                    string parent = empty.Groups[1].Value;
                    string replacement = parent + "providers:\n" +
                                         BuildDshProviderBlock(parent, baseUrl, model, contextWindow, architecture);
                    string suffix = text.Substring(empty.Index + empty.Length);
                    if (suffix.Length > 0 && !suffix.StartsWith("\n", StringComparison.Ordinal) &&
                        !suffix.StartsWith("\r", StringComparison.Ordinal))
                    {
                        suffix = "\n" + suffix;
                    }
                    return text.Substring(0, empty.Index) + replacement + suffix;
                }

                Match providers = DshProvidersLine.Match(text);
                if (providers.Success)
                {
                    string parent = providers.Groups["indent"].Value;
                    string block = BuildDshProviderBlock(parent, baseUrl, model, contextWindow, architecture);
                    string suffix = text.Substring(providers.Index + providers.Length);
                    if (suffix.Length > 0 && !suffix.StartsWith("\n", StringComparison.Ordinal) &&
                        !suffix.StartsWith("\r", StringComparison.Ordinal))
                    {
                        suffix = "\n" + suffix;
                    }
                    return text.Substring(0, providers.Index + providers.Length) +
                           "\n" + block + suffix;
                }
            }

            bool commentsOnly = Regex.IsMatch(text, @"\A(?:[ \t]*(?:#[^\n]*)?\n?)*\z");
            if (!topLevelList && !commentsOnly && !DshEmptyTopLevelArray.IsMatch(text))
            {
                return text;
            }

            string entryBlock = BuildDshPiAiEntry(baseUrl, model, contextWindow, architecture).TrimEnd('\n');
            Match emptyArray = DshEmptyTopLevelArray.Match(text);
            if (emptyArray.Success)
            {
                string before = text.Substring(0, emptyArray.Index);
                string after = text.Substring(emptyArray.Index + emptyArray.Length);
                if (after.StartsWith("\n", StringComparison.Ordinal))
                {
                    return before + entryBlock + after;
                }
                return before + entryBlock + (after.Length > 0 ? "\n" + after : "\n");
            }
            string trimmed = text.TrimEnd('\n');
            if (trimmed.Length == 0)
            {
                return entryBlock + "\n";
            }
            return trimmed + "\n" + entryBlock + "\n";
        }

        private static string BuildDshPiAiEntry(string baseUrl, string model, long contextWindow,
            string architecture)
        {
            return "- id: llm-pi-ai\n" +
                   "  name: \"@deepseek-ai/dsh-llm-pi-ai\"\n" +
                   "  config:\n" +
                   "    providers:\n" +
                   BuildDshProviderBlock("    ", baseUrl, model, contextWindow, architecture) + "\n";
        }

        private static string NormalizeDshProviderLayout(string text)
        {
            return Regex.Replace(text,
                @"(?m)^([ \t]*)providers:[ \t]*\{\}(?=[^\r\n])",
                "$1providers: {}\n");
        }

        internal static string BuildDshProviderBlock(
            string parentIndent, string baseUrl, string model, long contextWindow)
        {
            return BuildDshProviderBlock(parentIndent, baseUrl, model, contextWindow, null);
        }

        internal static string BuildDshProviderBlock(
            string parentIndent, string baseUrl, string model, long contextWindow,
            string architecture)
        {
            string child = parentIndent + "  ";
            string field = child + "  ";
            string effort = DefaultReasoningEffort(model, architecture);
            long window = contextWindow > 0
                ? contextWindow
                : SetupWizardForm.ContextTokens[SetupWizardForm.DefaultContextIndex];
            string windowText = window.ToString(CultureInfo.InvariantCulture);
            var rows = new List<string>();
            foreach (string level in ReasoningEfforts(model, architecture))
                rows.Add(field + "    " + level + ": " + level);
            string levels = string.Join("\n", rows.ToArray());
            return child + "basalt-qwen:\n" +
                   field + "apiKeyEnv: BASALT_API_KEY\n" +
                   field + "api: openai-completions\n" +
                   field + "baseURL: " + YamlScalar(baseUrl) + "\n" +
                   field + "reasoning: " + effort + "\n" +
                   field + "models:\n" +
                   field + "- id: " + YamlScalar(model) + "\n" +
                   field + "  name: " + YamlScalar(model) + "\n" +
                   field + "  contextWindow: " + windowText + "\n" +
                   field + "  maxOutputTokens: 65536\n" +
                   field + "  input: [text, image]\n" +
                   field + "  reasoningEfforts:\n" +
                   levels;
        }

        private static string NormalizeModelForAgent(string model)
        {
            string value = model ?? "";
            if (value.EndsWith("-NVFP4", StringComparison.OrdinalIgnoreCase))
            {
                return value.Substring(0, value.Length - "-NVFP4".Length);
            }
            if (value.EndsWith("-MXFP8", StringComparison.OrdinalIgnoreCase))
            {
                return value.Substring(0, value.Length - "-MXFP8".Length);
            }
            return value;
        }

        internal static string[] ReasoningEfforts(string model)
        {
            return ReasoningEfforts(model, null);
        }

        internal static string[] ReasoningEfforts(string model, string architecture)
        {
            string raw = (model ?? "").ToLowerInvariant();
            string id = Regex.Replace(raw, "[^a-z0-9]", "");
            string arch = Regex.Replace((architecture ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
            bool chineseQwen4 = raw.Contains("千问4") || raw.Contains("千问四") ||
                                raw.Contains("qwen四");
            if (id.Contains("qwen4") || chineseQwen4)
                return new[] { "low", "high", "xhigh" };
            if (id.Contains("museglimmer") || id.Contains("qwen38"))
            {
                if (id.Contains("museglimmer")) return new[] { "low", "medium", "high", "xhigh" };
                return new[] { "low", "medium", "xhigh" };
            }
            if (id.Contains("ernie55")) return new[] { "low", "medium", "high" };
            if (id.Contains("mistral5")) return new[] { "low", "high", "max" };
            if (id.Contains("deepseekv41") || id.Contains("deepseek41"))
                return new[] { "low", "high", "max" };
            // The selected model may use a custom alias that carries no family
            // name; the inspected architecture still identifies the family.
            if (arch.Contains("qwen4")) return new[] { "low", "high", "xhigh" };
            if (arch.Contains("museglimmer")) return new[] { "low", "medium", "high", "xhigh" };
            if (arch.Contains("qwen38")) return new[] { "low", "medium", "xhigh" };
            if (arch.Contains("ernie55")) return new[] { "low", "medium", "high" };
            if (arch.Contains("mistral5")) return new[] { "low", "high", "max" };
            if (arch.Contains("deepseek41")) return new[] { "low", "high", "max" };
            return new[] { "low", "medium", "high", "max" };
        }

        private static string DefaultReasoningEffort(string model)
        {
            return DefaultReasoningEffort(model, null);
        }

        private static string DefaultReasoningEffort(string model, string architecture)
        {
            string[] levels = ReasoningEfforts(model, architecture);
            // Official model-card / template defaults: Qwen4, Mistral 5, DeepSeek
            // 4.1 and ERNIE 5.5 default to high; Qwen3.8 and Muse Glimmer default
            // to xhigh; unknown families keep their previous top-level default.
            if (levels.Length == 3 && levels[0] == "low" &&
                ((levels[1] == "high" && (levels[2] == "xhigh" || levels[2] == "max")) ||
                 (levels[1] == "medium" && levels[2] == "high")))
                return "high";
            return levels[levels.Length - 1];
        }

        private static int FindDshYamlBlockEnd(string text, int start, int indentLength)
        {
            int lineStart = text.IndexOf('\n', start);
            if (lineStart < 0)
            {
                return text.Length;
            }
            lineStart++;
            while (lineStart < text.Length)
            {
                int lineEnd = text.IndexOf('\n', lineStart);
                if (lineEnd < 0)
                {
                    lineEnd = text.Length;
                }
                string line = text.Substring(lineStart, lineEnd - lineStart).TrimEnd('\r');
                string trimmed = line.Trim();
                if (trimmed.Length > 0 && !trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    int indent = 0;
                    while (indent < line.Length && line[indent] == ' ')
                    {
                        indent++;
                    }
                    if (indent <= indentLength)
                    {
                        return lineStart;
                    }
                }
                if (lineEnd >= text.Length)
                {
                    return text.Length;
                }
                lineStart = lineEnd + 1;
            }
            return text.Length;
        }

        private static void EnsureDshCredential(string apiKey)
        {
            EnsureDshCredential(apiKey, DshHome);
        }

        private static void EnsureDshCredential(string apiKey, string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                root = DshHome;
            }
            string file = Path.Combine(root, ".credentials.yaml");
            if (!Directory.Exists(root))
            {
                try
                {
                    Directory.CreateDirectory(root);
                }
                catch
                {
                    return;
                }
            }
            string key = string.IsNullOrWhiteSpace(apiKey) ? "local" : apiKey.Trim();
            if (File.Exists(file))
            {
                string text = File.ReadAllText(file);
                Match existing = Regex.Match(text, @"(?m)^(\s+BASALT_API_KEY\s*:\s*).*$");
                if (existing.Success)
                {
                    string updated = text.Substring(0, existing.Index) +
                        existing.Groups[1].Value + key +
                        text.Substring(existing.Index + existing.Length);
                    if (string.Equals(updated, text, StringComparison.Ordinal))
                    {
                        return;
                    }
                    Backup(file);
                    WriteUtf8(file, updated);
                    return;
                }

                Backup(file);
                string inserted;
                Match empty = Regex.Match(text, @"(?m)^refs:\s*\{\}\s*$");
                if (empty.Success)
                {
                    inserted = text.Substring(0, empty.Index) + "refs:\n  BASALT_API_KEY: " + key +
                              text.Substring(empty.Index + empty.Length);
                }
                else
                {
                    Match refs = Regex.Match(text, @"(?m)^refs:\s*$");
                    if (refs.Success)
                    {
                        int insert = refs.Index + refs.Length;
                        inserted = text.Substring(0, insert) + "\n  BASALT_API_KEY: " + key +
                                  text.Substring(insert);
                    }
                    else
                    {
                        inserted = text.TrimEnd() + "\nrefs:\n  BASALT_API_KEY: " + key + "\n";
                    }
                }
                WriteUtf8(file, inserted);
                return;
            }

            WriteUtf8(file, "refs:\n  BASALT_API_KEY: " + key + "\n");
        }

        private static int LocalBasaltPort(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return 0;
            }
            string value = url.Trim();
            if (value.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                value = "http://" + value;
            }
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri))
            {
                return 0;
            }
            if (!uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }
            return ServerEndpoint.InPool(uri.Port) || uri.Port == ServerEndpoint.FixedPort ? uri.Port : 0;
        }

        private static bool IsBasaltUrl(string url)
        {
            return LocalBasaltPort(url) > 0;
        }

        private static bool IsCurrentBasaltUrl(string url)
        {
            return LocalBasaltPort(url) == ServerEndpoint.Port;
        }

        private static void InspectDshState(string config, out bool hasBasalt,
            out bool providerReady, out bool isDefault)
        {
            hasBasalt = false;
            providerReady = false;
            isDefault = false;
            if (string.IsNullOrWhiteSpace(config) || !File.Exists(config))
            {
                return;
            }
            try
            {
                string text = (File.ReadAllText(config) ?? "").Replace("\r\n", "\n");
                InspectDshTexts(new[] { text }, out hasBasalt, out providerReady, out isDefault);
            }
            catch
            {
                hasBasalt = false;
                providerReady = false;
                isDefault = false;
            }
        }

        private static void InspectDshConfigs(IList<string> configs, out bool hasBasalt,
            out bool providerReady, out bool isDefault)
        {
            hasBasalt = false;
            providerReady = false;
            isDefault = false;
            var texts = new List<string>();
            if (configs != null)
            {
                foreach (string config in configs)
                {
                    if (string.IsNullOrWhiteSpace(config) || !File.Exists(config))
                    {
                        continue;
                    }
                    try
                    {
                        texts.Add((File.ReadAllText(config) ?? "").Replace("\r\n", "\n"));
                    }
                    catch
                    {
                    }
                }
            }
            InspectDshTexts(texts, out hasBasalt, out providerReady, out isDefault);
        }

        private static void InspectDshTexts(IList<string> texts, out bool hasBasalt,
            out bool providerReady, out bool isDefault)
        {
            hasBasalt = false;
            providerReady = false;
            isDefault = false;
            if (texts == null || texts.Count == 0)
            {
                return;
            }
            string providerBlock = null;
            bool entryFound = false;
            for (int i = texts.Count - 1; i >= 0; i--)
            {
                string entry = GetDshPiAiEntryBlock(texts[i]);
                if (entry == null)
                {
                    continue;
                }
                entryFound = true;
                providerBlock = GetDshProviderBlock(entry);
                break;
            }
            if (!entryFound)
            {
                for (int i = texts.Count - 1; i >= 0; i--)
                {
                    providerBlock = GetDshProviderBlock(texts[i]);
                    if (providerBlock != null)
                    {
                        break;
                    }
                }
            }
            hasBasalt = !string.IsNullOrEmpty(providerBlock);
            if (hasBasalt)
            {
                bool hasImages = Regex.IsMatch(providerBlock,
                    @"(?m)^\s*input:\s*\[[^\]]*\bimage\b[^\]]*\]\s*$|^\s*-\s*image\s*$");
                bool hasReasoning = Regex.IsMatch(providerBlock,
                    @"(?m)^\s*reasoningEfforts:\s*$");
                bool hasCurrentUrl = Regex.IsMatch(providerBlock,
                    @"(?im)^\s*baseURL:\s*[""']?https?://(?:127\.0\.0\.1|localhost):" +
                    ServerEndpoint.Port + @"(?:[/""']|$)");
                providerReady = hasImages && hasReasoning && hasCurrentUrl;
            }

            string defaultBlock = null;
            for (int i = texts.Count - 1; i >= 0; i--)
            {
                defaultBlock = GetDshDefaultBlock(texts[i]);
                if (!string.IsNullOrEmpty(defaultBlock))
                {
                    break;
                }
            }
            bool defaultIsBasalt = !string.IsNullOrEmpty(defaultBlock) &&
                Regex.IsMatch(defaultBlock, @"(?m)^\s*provider:\s*basalt(?:-qwen)?\s*$");
            bool hasModel = !string.IsNullOrEmpty(defaultBlock) &&
                Regex.IsMatch(defaultBlock, @"(?m)^\s*model:\s*\S.+$");
            isDefault = defaultIsBasalt && hasModel;
            if (!hasBasalt && defaultIsBasalt)
            {
                hasBasalt = true;
            }
        }

        private static string GetDshPiAiEntryBlock(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            Match match = DshPiAiEntry.Match(text);
            if (!match.Success)
            {
                return null;
            }
            int end = FindDshYamlBlockEnd(text, match.Index, 0);
            return text.Substring(match.Index, end - match.Index);
        }

        private static bool IsDshBasaltPresent(string config)
        {
            bool hasBasalt;
            bool providerReady;
            bool isDefault;
            InspectDshState(config, out hasBasalt, out providerReady, out isDefault);
            return hasBasalt;
        }

        private static bool IsDshConfigured(string config)
        {
            bool hasBasalt;
            bool providerReady;
            bool isDefault;
            InspectDshState(config, out hasBasalt, out providerReady, out isDefault);
            return providerReady;
        }

        private static string GetDshProviderBlock(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            Match match = DshBasaltProvider.Match(text);
            if (!match.Success)
            {
                return null;
            }
            int end = FindDshYamlBlockEnd(text, match.Index,
                match.Groups["indent"].Length);
            return text.Substring(match.Index, end - match.Index);
        }

        private static string GetDshDefaultBlock(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            Match match = DshDefaultBlock.Match(text);
            if (!match.Success)
            {
                return null;
            }
            int end = text.IndexOf("\n- id:", match.Index + 1,
                StringComparison.Ordinal);
            return end >= 0
                ? text.Substring(match.Index, end - match.Index)
                : text.Substring(match.Index);
        }

        private static AgentPresetOutcome UndoDsh()
        {
            List<string> configs = FindDshConfigTargets();
            if (configs.Count == 0)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "没有找到 DeepSeek Harness 配置，未做修改。"
                };
            }

            var updates = new List<KeyValuePair<string, string>>();
            foreach (string config in configs)
            {
                string original = File.ReadAllText(config);
                string text = original.Replace("\r\n", "\n");
                bool providerRemoved;
                bool defaultRemoved;
                text = RemoveDshBasaltProvider(text, out providerRemoved);
                text = RemoveDshDefaultBasaltBlock(text, out defaultRemoved);
                if (providerRemoved || defaultRemoved)
                {
                    updates.Add(new KeyValuePair<string, string>(config, text));
                }
            }
            bool credentialRemoved = RemoveDshCredential();
            if (updates.Count == 0 && !credentialRemoved)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "当前没有可取消的 Basalt 接入。"
                };
            }

            foreach (KeyValuePair<string, string> update in updates)
            {
                Backup(update.Key);
                WriteUtf8(update.Key, update.Value);
            }
            return new AgentPresetOutcome
            {
                Applied = true,
                Message = "已取消接入，重启软件后生效。"
            };
        }

        private static string RemoveDshBasaltProvider(string text, out bool changed)
        {
            changed = false;
            Match provider = DshBasaltProvider.Match(text);
            if (!provider.Success)
            {
                return text;
            }

            int start = provider.Index;
            int indent = provider.Groups["indent"].Length;
            int end = FindDshYamlBlockEnd(text, start, indent);
            string updated = text.Remove(start, end - start);
            changed = true;
            return CollapseDshProvidersIfEmpty(updated, start, Math.Max(0, indent - 2));
        }

        private static string CollapseDshProvidersIfEmpty(
            string text, int providerStart, int parentIndent)
        {
            string prefix = text.Substring(0, Math.Min(providerStart, text.Length));
            MatchCollection matches = DshProvidersLine.Matches(prefix);
            if (matches.Count == 0)
            {
                return text;
            }
            Match providers = matches[matches.Count - 1];
            int lineStart = providers.Index + providers.Length;
            if (lineStart < text.Length && text[lineStart] == '\r')
            {
                lineStart++;
            }
            if (lineStart < text.Length && text[lineStart] == '\n')
            {
                lineStart++;
            }

            bool hasChild = false;
            while (lineStart < text.Length)
            {
                int lineEnd = text.IndexOf('\n', lineStart);
                if (lineEnd < 0)
                {
                    lineEnd = text.Length;
                }
                string line = text.Substring(lineStart, lineEnd - lineStart).TrimEnd('\r');
                string trimmed = line.Trim();
                if (trimmed.Length > 0 && !trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    int indent = 0;
                    while (indent < line.Length && line[indent] == ' ')
                    {
                        indent++;
                    }
                    hasChild = indent > parentIndent;
                    break;
                }
                if (lineEnd >= text.Length)
                {
                    break;
                }
                lineStart = lineEnd + 1;
            }

            if (hasChild)
            {
                return text;
            }
            string replacement = providers.Groups["indent"].Value + "providers: {}";
            string suffix = text.Substring(providers.Index + providers.Length);
            if (suffix.Length > 0 && !suffix.StartsWith("\n", StringComparison.Ordinal) &&
                !suffix.StartsWith("\r", StringComparison.Ordinal))
            {
                suffix = "\n" + suffix;
            }
            return text.Substring(0, providers.Index) + replacement + suffix;
        }

        private static string RemoveDshDefaultBasaltBlock(string text, out bool changed)
        {
            changed = false;
            Match match = DshDefaultBlock.Match(text);
            if (!match.Success)
            {
                return text;
            }

            int start = match.Index;
            int end = FindDshYamlBlockEnd(text, start, 0);
            string block = text.Substring(start, end - start);
            if (!Regex.IsMatch(block,
                @"(?m)^\s*provider:\s*basalt(?:-qwen)?\s*$"))
            {
                return text;
            }

            string before = text.Substring(0, start).TrimEnd('\n');
            string after = end < text.Length
                ? text.Substring(end).TrimStart('\n')
                : "";
            string updated = before;
            if (updated.Length > 0 && after.Length > 0)
            {
                updated += "\n";
            }
            updated += after;
            changed = true;
            return updated.TrimEnd() + "\n";
        }

        private static bool RemoveDshCredential()
        {
            bool changed = false;
            foreach (string root in DshHomeRoots())
            {
                changed |= RemoveDshCredential(root);
            }
            return changed;
        }

        private static bool RemoveDshCredential(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return false;
            }
            string file = Path.Combine(root, ".credentials.yaml");
            if (!File.Exists(file))
            {
                return false;
            }

            string original = File.ReadAllText(file);
            string updated = Regex.Replace(original,
                @"(?m)^[ \t]*BASALT_API_KEY\s*:[^\r\n]*(?:\r?\n)?", "");
            if (string.Equals(original, updated, StringComparison.Ordinal))
            {
                return false;
            }

            updated = CollapseEmptyDshRefs(updated);
            Backup(file);
            WriteUtf8(file, updated);
            return true;
        }

        private static string CollapseEmptyDshRefs(string text)
        {
            Match refs = Regex.Match(text, @"(?m)^([ \t]*)refs:\s*$");
            if (!refs.Success)
            {
                return text;
            }
            int indent = refs.Groups[1].Length;
            int end = FindDshYamlBlockEnd(text, refs.Index, indent);
            string block = text.Substring(refs.Index, end - refs.Index);
            string[] lines = block.Split('\n');
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Trim().Length == 0)
                {
                    continue;
                }
                int childIndent = 0;
                while (childIndent < line.Length && line[childIndent] == ' ')
                {
                    childIndent++;
                }
                if (childIndent > indent)
                {
                    return text;
                }
            }

            string replacement = refs.Groups[1].Value + "refs: {}";
            string suffix = text.Substring(refs.Index + refs.Length);
            if (suffix.Length > 0 && !suffix.StartsWith("\n", StringComparison.Ordinal) &&
                !suffix.StartsWith("\r", StringComparison.Ordinal))
            {
                suffix = "\n" + suffix;
            }
            return text.Substring(0, refs.Index) + replacement + suffix;
        }

        private static bool IsWorkBuddyConfigured(string config)
        {
            bool hasBasalt;
            return IsWorkBuddyConfigured(config, out hasBasalt);
        }

        private static bool IsWorkBuddyConfigured(string config, out bool hasBasalt)
        {
            hasBasalt = false;
            if (string.IsNullOrWhiteSpace(config) || !File.Exists(config))
            {
                return false;
            }
            try
            {
                object parsed = new JavaScriptSerializer().DeserializeObject(
                    File.ReadAllText(config));
                var list = parsed as IList;
                if (list == null)
                {
                    return false;
                }
                foreach (object item in list)
                {
                    var entry = item as Dictionary<string, object>;
                    if (entry == null)
                    {
                        continue;
                    }
                    string url = entry.ContainsKey("url")
                        ? Convert.ToString(entry["url"])
                        : "";
                    if (!IsBasaltUrl(url))
                    {
                        continue;
                    }
                    hasBasalt = true;
                    if (!IsCurrentBasaltUrl(url))
                    {
                        // A config left on an old pool port is still a Basalt
                        // entry (so Undo can find it), but it is not ready until
                        // Retarget or a re-apply updates the URL.
                        continue;
                    }
                    bool images = false;
                    bool reasoning = false;
                    try
                    {
                        if (entry.ContainsKey("supportsImages"))
                        {
                            images = Convert.ToBoolean(entry["supportsImages"]);
                        }
                        if (entry.ContainsKey("supportsReasoning"))
                        {
                            reasoning = Convert.ToBoolean(entry["supportsReasoning"]);
                        }
                    }
                    catch
                    {
                        continue;
                    }
                    var settings = entry.ContainsKey("reasoning")
                        ? entry["reasoning"] as Dictionary<string, object>
                        : null;
                    bool levels = settings != null &&
                        settings.ContainsKey("defaultEffort") &&
                        settings.ContainsKey("supportedEfforts");
                    if (images && reasoning && levels)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static AgentPresetOutcome UndoWorkBuddy()
        {
            List<string> files = FindWorkBuddyConfigFiles();
            if (files.Count == 0)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "没有找到 WorkBuddy 配置，未做修改。"
                };
            }

            var serializer = new JavaScriptSerializer();
            var updates = new List<KeyValuePair<string, string>>();
            foreach (string file in files)
            {
                var parsed = serializer.DeserializeObject(File.ReadAllText(file)) as IList;
                if (parsed == null)
                {
                    return new AgentPresetOutcome
                    {
                        Applied = false,
                        Message = "WorkBuddy 配置格式异常，未做修改。"
                    };
                }

                bool anyManaged = false;
                foreach (object item in parsed)
                {
                    var entry = item as Dictionary<string, object>;
                    string url = entry != null && entry.ContainsKey("url")
                        ? Convert.ToString(entry["url"])
                        : "";
                    if (ManagedModel(entry) && IsBasaltUrl(url))
                    {
                        anyManaged = true;
                        break;
                    }
                }

                var kept = new ArrayList();
                bool removed = false;
                foreach (object item in parsed)
                {
                    var entry = item as Dictionary<string, object>;
                    string url = entry != null && entry.ContainsKey("url")
                        ? Convert.ToString(entry["url"])
                        : "";
                    bool isTarget = anyManaged
                        ? (ManagedModel(entry) && IsBasaltUrl(url))
                        : IsBasaltUrl(url);
                    if (isTarget)
                    {
                        removed = true;
                        continue;
                    }
                    kept.Add(item);
                }
                if (removed)
                {
                    updates.Add(new KeyValuePair<string, string>(file, serializer.Serialize(kept)));
                }
            }

            if (updates.Count == 0)
            {
                return new AgentPresetOutcome
                {
                    Applied = false,
                    Message = "当前没有可取消的 Basalt 模型。"
                };
            }

            foreach (KeyValuePair<string, string> update in updates)
            {
                Backup(update.Key);
                WriteUtf8(update.Key, update.Value);
            }
            return new AgentPresetOutcome
            {
                Applied = true,
                Message = "已取消接入，重启软件后生效。"
            };
        }

        private static string YamlScalar(string value)
        {
            string text = value ?? "";
            if (Regex.IsMatch(text, @"^[A-Za-z0-9_./:+-]+$"))
            {
                return text;
            }
            return "'" + text.Replace("'", "''") + "'";
        }

        private static void Backup(string file)
        {
            if (!File.Exists(file))
            {
                return;
            }
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            File.Copy(file, file + ".bak-" + stamp, false);
        }

        private static void WriteUtf8(string file, string text)
        {
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }

        private static string FindShortcut(params string[] names)
        {
            List<string> files = EnumerateShortcutFiles();

            // Prefer an exact shortcut name. WorkBuddy, for example, also ships
            // a "WorkBuddy 积分挂件" shortcut that must not be launched instead
            // of the main application.
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (IsWidgetShortcutName(name))
                {
                    continue;
                }
                foreach (string wanted in names)
                {
                    if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return file;
                    }
                }
            }

            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (IsWidgetShortcutName(name))
                {
                    continue;
                }
                foreach (string wanted in names)
                {
                    if (name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return file;
                    }
                }
            }
            return null;
        }

        private static void AddRoot(List<string> roots, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                roots.Add(path);
            }
        }

        private static bool OpenShortcut(string name)
        {
            string shortcut = FindShortcut(name);
            if (shortcut != null)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = shortcut,
                    UseShellExecute = true
                });
                return true;
            }

            string executable = FindExecutable(name + ".exe", name + " Launcher.exe");
            if (executable != null)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = true
                });
                return true;
            }
            return false;
        }

        private static string FindExecutable(params string[] names)
        {
            foreach (string name in names)
            {
                foreach (RegistryKey root in new[]
                {
                    Registry.CurrentUser,
                    Registry.LocalMachine
                })
                {
                    try
                    {
                        using (RegistryKey key = root.OpenSubKey(
                            @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name))
                        {
                            string path = key == null ? null : key.GetValue(null) as string;
                            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path.Trim('"')))
                            {
                                return path.Trim('"');
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            var roots = new List<string>();
            AddRoot(roots, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs"));
            AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

            foreach (string root in roots)
            {
                foreach (string name in names)
                {
                    try
                    {
                        string[] matches = Directory.GetFiles(root, name,
                            SearchOption.AllDirectories);
                        if (matches.Length > 0)
                        {
                            return matches[0];
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }
    }
}
