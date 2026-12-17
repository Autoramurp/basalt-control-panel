using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace BasaltLauncher
{
    internal enum LauncherInstallationState
    {
        Installed,
        Portable,
        Conflict,
        Ambiguous,
        Damaged,
        Unconfirmed
    }

    internal enum LauncherPackageMarkerState
    {
        Missing,
        ValidX64,
        ValidArm64,
        Invalid
    }

    internal sealed class LauncherInstallRegistryEntry
    {
        internal string View = "";
        internal string KeyName = "";
        internal string InstallLocation = "";
        internal string AppPath = "";
        internal string UninstallString = "";
        internal string DisplayIcon = "";
    }

    internal sealed class LauncherInstallEvidence
    {
        internal string ExecutablePath = "";
        internal string ExecutableDirectory = "";
        internal WindowsArchitectureSnapshot Snapshot;
        internal bool RegistryReadSucceeded = true;
        internal string RegistryReadDetail = "";
        internal readonly List<LauncherInstallRegistryEntry> Registrations =
            new List<LauncherInstallRegistryEntry>();
        internal bool UninstallerExecutableExists;
        internal bool UninstallerDataExists;
        internal LauncherPackageMarkerState PackageMarkerState =
            LauncherPackageMarkerState.Missing;
    }

    internal sealed class LauncherInstallationInspection
    {
        internal LauncherInstallationState State = LauncherInstallationState.Unconfirmed;
        internal string Message = "";
        internal string Detail = "";
        internal string ExecutableDirectory = "";
        internal string InstallDirectory = "";
        internal string RegisteredDirectory = "";
        internal WindowsArchitectureSnapshot Snapshot;
        internal LauncherInstallRegistryEntry Registration;

        internal bool IsInstalled
        {
            get { return State == LauncherInstallationState.Installed; }
        }

        internal bool IsPortable
        {
            get { return State == LauncherInstallationState.Portable; }
        }

        internal bool RequiresManualInstall
        {
            get { return !IsInstalled && !IsPortable; }
        }
    }

    /// <summary>
    /// Pure installation-kind classifier. The only trusted install proof is an
    /// exact Inno AppId registration for this product whose normalized directory
    /// equals the running EXE directory, backed by the local uninstaller files.
    /// Path prefixes, a same-named other product and an architecture marker
    /// copied beside a portable EXE are never install proof.
    /// </summary>
    internal static class LauncherInstallClassifier
    {
        internal const string AppId = "{B7E1B6B4-6E6D-4A56-9A3E-6D4F6B1C2A90}";
        internal const string UninstallKeyName = AppId + "_is1";
        internal const string UninstallerExecutable = "unins000.exe";
        internal const string UninstallerData = "unins000.dat";

        internal static bool TryNormalizeDirectory(string raw, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            string value = raw.Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                value = value.Substring(1, value.Length - 2).Trim();
            }
            if (value.Length == 0 || value.IndexOf('"') >= 0 ||
                value.IndexOf('\0') >= 0 || value.IndexOf('\r') >= 0 ||
                value.IndexOf('\n') >= 0)
            {
                return false;
            }
            try
            {
                if (!Path.IsPathRooted(value))
                {
                    return false;
                }
                string full = Path.GetFullPath(value);
                full = full.TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                if (full.Length == 2 && full[1] == ':')
                {
                    full += Path.DirectorySeparatorChar;
                }
                if (full.Length == 0)
                {
                    return false;
                }
                normalized = full;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool SameDirectory(string left, string right)
        {
            string a;
            string b;
            if (!TryNormalizeDirectory(left, out a) ||
                !TryNormalizeDirectory(right, out b))
            {
                return false;
            }
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        internal static LauncherInstallationInspection Classify(
            LauncherInstallEvidence evidence)
        {
            var result = new LauncherInstallationInspection();
            if (evidence == null)
            {
                result.State = LauncherInstallationState.Unconfirmed;
                result.Message = "缺少安装状态证据，无法确认当前控制台是否为安装版；已停用自动更新，请手动下载安装包。";
                result.Detail = "evidence=null";
                return result;
            }
            result.Snapshot = evidence.Snapshot;
            string executableDirectoryRaw = evidence.ExecutableDirectory;
            if (string.IsNullOrWhiteSpace(executableDirectoryRaw) &&
                !string.IsNullOrWhiteSpace(evidence.ExecutablePath))
            {
                try
                {
                    executableDirectoryRaw = Path.GetDirectoryName(
                        Path.GetFullPath(evidence.ExecutablePath));
                }
                catch
                {
                    executableDirectoryRaw = "";
                }
            }
            string executableDirectory;
            if (!TryNormalizeDirectory(executableDirectoryRaw,
                    out executableDirectory))
            {
                result.State = LauncherInstallationState.Unconfirmed;
                result.Message = "无法确定当前控制台程序所在目录；已停用自动更新，请手动下载安装包。";
                result.Detail = "invalid executable directory";
                return result;
            }
            result.ExecutableDirectory = executableDirectory;

            List<LauncherInstallRegistryEntry> distinct =
                DistinctRegistrations(evidence.Registrations);
            result.Detail = string.Format(
                "exeDir={0}; regs={1}; uninsExe={2}; uninsDat={3}; marker={4}; registryRead={5}",
                executableDirectory, distinct.Count,
                evidence.UninstallerExecutableExists,
                evidence.UninstallerDataExists,
                evidence.PackageMarkerState,
                evidence.RegistryReadSucceeded);

            if (!evidence.RegistryReadSucceeded)
            {
                result.State = LauncherInstallationState.Unconfirmed;
                result.Message =
                    "无法读取当前用户的 Basalt 控制台安装登记，不能确认当前是否为安装版；为避免误覆盖，已停用自动更新。请手动下载安装包。";
                if (!string.IsNullOrWhiteSpace(evidence.RegistryReadDetail))
                {
                    result.Detail += "; " + evidence.RegistryReadDetail;
                }
                return result;
            }

            if (distinct.Count == 0)
            {
                if (evidence.UninstallerExecutableExists ||
                    evidence.UninstallerDataExists)
                {
                    result.State = LauncherInstallationState.Unconfirmed;
                    result.Message =
                        "当前目录存在 unins000.exe 或 unins000.dat，但没有找到 Basalt 控制台的安装登记，无法确认安装状态；已停用自动更新，请手动下载安装包。";
                    return result;
                }
                result.State = LauncherInstallationState.Portable;
                result.Message = "未找到安装登记且当前目录没有卸载文件，按便携版处理。";
                return result;
            }

            if (distinct.Count > 1)
            {
                var locations = new List<string>();
                foreach (LauncherInstallRegistryEntry item in distinct)
                {
                    string location;
                    if (TryNormalizeDirectory(item.InstallLocation, out location) &&
                        !locations.Contains(location))
                    {
                        locations.Add(location);
                    }
                    else if (TryNormalizeDirectory(item.AppPath, out location) &&
                        !locations.Contains(location))
                    {
                        locations.Add(location);
                    }
                }
                result.State = LauncherInstallationState.Ambiguous;
                result.Message =
                    "检测到多个不同的 Basalt 控制台安装登记" +
                    (locations.Count > 0
                        ? "（" + string.Join("；", locations.ToArray()) + "）"
                        : "") +
                    "，无法确定应更新哪个目录；已停用自动更新，请手动下载安装包或先清理重复登记。";
                if (locations.Count > 0)
                {
                    result.RegisteredDirectory = locations[0];
                }
                return result;
            }

            LauncherInstallRegistryEntry entry = distinct[0];
            result.Registration = entry;
            string installLocation;
            string appPath;
            if (!TryNormalizeDirectory(entry.InstallLocation, out installLocation) ||
                !TryNormalizeDirectory(entry.AppPath, out appPath))
            {
                result.State = LauncherInstallationState.Damaged;
                result.Message =
                    "Basalt 控制台安装登记缺少有效的 InstallLocation 或 Inno Setup: App Path，安装状态可能已损坏；已停用自动更新，请手动下载安装包修复。";
                return result;
            }
            result.RegisteredDirectory = installLocation;
            if (!string.Equals(installLocation, appPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                result.State = LauncherInstallationState.Damaged;
                result.Message =
                    "安装登记中的 InstallLocation（" + installLocation +
                    "）与 Inno Setup: App Path（" + appPath +
                    "）不一致，无法确认安装位置；已停用自动更新，请手动下载安装包修复。";
                return result;
            }
            if (!string.Equals(installLocation, executableDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                result.State = LauncherInstallationState.Conflict;
                result.Message =
                    "系统登记的 Basalt 控制台安装位置是 \"" + installLocation +
                    "\"，当前运行副本位于 \"" + executableDirectory +
                    "\"。为避免覆盖另一处安装，已停用自动更新；请打开下载页面手动安装，或启动登记目录中的控制台。";
                return result;
            }
            if (evidence.PackageMarkerState == LauncherPackageMarkerState.Invalid)
            {
                result.State = LauncherInstallationState.Damaged;
                result.Message =
                    "安装登记指向当前目录，但 install-arch.txt 内容无效，无法确认程序架构；已停用自动更新，请手动下载安装包修复。";
                return result;
            }
            if (!evidence.UninstallerExecutableExists ||
                !evidence.UninstallerDataExists)
            {
                result.State = LauncherInstallationState.Damaged;
                result.Message =
                    "安装登记指向当前目录，但缺少本地卸载程序或数据文件（unins000.exe / unins000.dat），安装可能不完整或已损坏；已停用自动更新，请手动下载安装包修复。";
                return result;
            }

            result.State = LauncherInstallationState.Installed;
            result.InstallDirectory = executableDirectory;
            result.Message = "已确认当前目录是系统登记的安装位置。";
            return result;
        }

        private static List<LauncherInstallRegistryEntry> DistinctRegistrations(
            IList<LauncherInstallRegistryEntry> registrations)
        {
            var result = new List<LauncherInstallRegistryEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (registrations == null)
            {
                return result;
            }
            foreach (LauncherInstallRegistryEntry entry in registrations)
            {
                if (entry == null)
                {
                    continue;
                }
                string key = (entry.KeyName ?? "").Trim();
                if (!string.Equals(key, UninstallKeyName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string canonical = Canonical(entry);
                if (seen.Add(canonical))
                {
                    result.Add(entry);
                }
            }
            return result;
        }

        private static string Canonical(LauncherInstallRegistryEntry entry)
        {
            return (entry.KeyName ?? "").Trim() + "|" +
                CanonicalPath(entry.InstallLocation) + "|" +
                CanonicalPath(entry.AppPath) + "|" +
                (entry.UninstallString ?? "").Trim() + "|" +
                (entry.DisplayIcon ?? "").Trim();
        }

        private static string CanonicalPath(string raw)
        {
            string normalized;
            return TryNormalizeDirectory(raw, out normalized)
                ? normalized.ToUpperInvariant()
                : (raw ?? "").Trim();
        }
    }

    /// <summary>
    /// Live read-only detector: snapshots the current user's two registry views
    /// and local files, then delegates all decisions to the pure classifier.
    /// Registered uninstall commands are never executed.
    /// </summary>
    internal static class LauncherInstallDetector
    {
        internal const string UninstallRegistryPath =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

        internal static LauncherInstallationInspection Inspect(string executablePath)
        {
            string executable = "";
            string directory = "";
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                try
                {
                    executable = Path.GetFullPath(
                        executablePath.Trim().Trim('"'));
                    directory = Path.GetDirectoryName(executable) ?? "";
                }
                catch
                {
                    executable = executablePath;
                    directory = "";
                }
            }
            WindowsArchitectureSnapshot snapshot = WindowsArchitecture.Detect(directory);
            var evidence = new LauncherInstallEvidence
            {
                ExecutablePath = executable,
                ExecutableDirectory = directory,
                Snapshot = snapshot,
                PackageMarkerState = ReadMarkerState(directory),
                UninstallerExecutableExists = FileExists(directory,
                    LauncherInstallClassifier.UninstallerExecutable),
                UninstallerDataExists = FileExists(directory,
                    LauncherInstallClassifier.UninstallerData)
            };
            bool complete;
            string detail;
            List<LauncherInstallRegistryEntry> registrations =
                ReadCurrentUserRegistrations(out complete, out detail);
            evidence.RegistryReadSucceeded = complete;
            evidence.RegistryReadDetail = detail;
            evidence.Registrations.AddRange(registrations);
            return LauncherInstallClassifier.Classify(evidence);
        }

        internal static List<LauncherInstallRegistryEntry> ReadCurrentUserRegistrations(
            out bool complete, out string detail)
        {
            var entries = new List<LauncherInstallRegistryEntry>();
            var failures = new List<string>();
            int succeeded = 0;
            RegistryView[] views = { RegistryView.Registry64, RegistryView.Registry32 };
            foreach (RegistryView view in views)
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(
                        RegistryHive.CurrentUser, view))
                    using (RegistryKey uninstall = baseKey.OpenSubKey(
                        UninstallRegistryPath, false))
                    {
                        succeeded++;
                        if (uninstall == null)
                        {
                            continue;
                        }
                        using (RegistryKey key = uninstall.OpenSubKey(
                            LauncherInstallClassifier.UninstallKeyName, false))
                        {
                            if (key == null)
                            {
                                continue;
                            }
                            entries.Add(new LauncherInstallRegistryEntry
                            {
                                View = view.ToString(),
                                KeyName = LauncherInstallClassifier.UninstallKeyName,
                                InstallLocation = ReadString(key, "InstallLocation"),
                                AppPath = ReadString(key, "Inno Setup: App Path"),
                                UninstallString = ReadString(key, "UninstallString"),
                                DisplayIcon = ReadString(key, "DisplayIcon")
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(view + ": " + ex.Message);
                }
            }
            complete = succeeded > 0 && failures.Count == 0;
            detail = failures.Count == 0
                ? "views=" + succeeded
                : string.Join("; ", failures.ToArray());
            return entries;
        }

        private static string ReadString(RegistryKey key, string name)
        {
            try
            {
                object value = key.GetValue(name, null, RegistryValueOptions.None);
                return value == null ? "" : Convert.ToString(value) ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static bool FileExists(string directory, string fileName)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return false;
            }
            try
            {
                return File.Exists(Path.Combine(directory, fileName));
            }
            catch
            {
                return false;
            }
        }

        private static LauncherPackageMarkerState ReadMarkerState(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return LauncherPackageMarkerState.Missing;
            }
            try
            {
                string path = Path.Combine(directory,
                    WindowsArchitecture.PackageMarkerFile);
                if (!File.Exists(path))
                {
                    return LauncherPackageMarkerState.Missing;
                }
                string text = (File.ReadAllText(path) ?? "")
                    .Trim().ToLowerInvariant();
                if (text == "arm64" || text == "aarch64")
                {
                    return LauncherPackageMarkerState.ValidArm64;
                }
                if (text == "x64" || text == "amd64" || text == "x86_64")
                {
                    return LauncherPackageMarkerState.ValidX64;
                }
                return LauncherPackageMarkerState.Invalid;
            }
            catch
            {
                return LauncherPackageMarkerState.Invalid;
            }
        }
    }
}