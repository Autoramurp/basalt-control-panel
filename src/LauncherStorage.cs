using System;
using System.IO;

namespace BasaltLauncher
{
    /// <summary>
    /// Central storage entry point for the control panel.
    ///
    /// Confirmed installed copies migrate legacy files once into
    /// {app}\Config / Data / Logs (or an isolated per-install fallback when
    /// the install directory is read-only). Portable and uncertain copies keep
    /// the legacy locations. Relative engine/model paths are still resolved
    /// against LauncherDirectory, never against Config.
    /// </summary>
    internal static class LauncherStorage
    {
        private static readonly object Sync = new object();
        private static LauncherStorageLayoutEngine engine;

        internal static string LauncherDirectory
        {
            get
            {
                lock (Sync)
                {
                    if (engine != null) return engine.RootDirectory;
                }
                return ComputeLauncherDirectory();
            }
        }

        internal static string FallbackDirectory
        {
            get
            {
                string directory;
                lock (Sync)
                {
                    directory = engine != null
                        ? engine.LegacyFallbackDirectory
                        : ComputeLegacyFallbackDirectory();
                }
                try
                {
                    Directory.CreateDirectory(directory);
                    return directory;
                }
                catch
                {
                    string temp = Path.Combine(Path.GetTempPath(), "Basalt");
                    try { Directory.CreateDirectory(temp); } catch { }
                    return temp;
                }
            }
        }

        internal static string PathsReadPath { get { return PreparedEngine().GetReadPath("launcher_paths.ini"); } }
        internal static string PathsWritePath { get { return PreparedEngine().GetWritePath("launcher_paths.ini"); } }
        internal static string PrefsReadPath { get { return PreparedEngine().GetReadPath("control_prefs.ini"); } }
        internal static string PrefsWritePath { get { return PreparedEngine().GetWritePath("control_prefs.ini"); } }
        internal static string OfficialCredentialWritePath { get { return PreparedEngine().GetWritePath("official_install_credentials.ini"); } }
        internal static string HistoryPath { get { return PreparedEngine().HistoryPath; } }
        internal static string ErrorLogPath { get { return PreparedEngine().ErrorLogPath; } }

        /// <summary>
        /// Must be called by the UI process before the first read of language,
        /// theme, paths or history. Every property also calls it lazily so unit
        /// tests and helper entry points get the same ordering guarantee.
        /// </summary>
        internal static void PrepareAtStartup()
        {
            EnsurePrepared(true);
        }

        internal static bool AppendErrorLog(string message)
        {
            LauncherStorageLayoutEngine current = PreparedEngine();
            string actualPath;
            return current.AppendErrorLog(message, out actualPath);
        }

        internal static string ConsumeStartupNotice()
        {
            LauncherStorageLayoutEngine current = PreparedEngine();
            return current.StartupNotice;
        }

        internal static bool ConfirmFirstRunHealthy()
        {
            LauncherStorageLayoutEngine current = PreparedEngine();
            int before = current.Warnings.Count;
            bool changed = current.ConfirmFirstRunHealthy();
            LogNewWarnings(current, before);
            return changed;
        }

        internal static LauncherStorageRollbackReport PrepareLegacyRollback()
        {
            LauncherStorageLayoutEngine current = PreparedEngine();
            return current.PrepareLegacyRollback();
        }

        /// <summary>Deterministic test seam: restore with ResetForTests().</summary>
        internal static void ConfigureForTests(string rootDirectory, string legacyFallbackDirectory,
            LauncherInstallationState installState, Func<string, bool> canWriteOverride,
            Action<string> testHook)
        {
            lock (Sync)
            {
                engine = new LauncherStorageLayoutEngine(rootDirectory, legacyFallbackDirectory,
                    installState, canWriteOverride, testHook);
            }
        }

        internal static void ResetForTests()
        {
            lock (Sync)
            {
                engine = null;
            }
        }

        private static LauncherStorageLayoutEngine PreparedEngine()
        {
            return EnsurePrepared(true);
        }

        private static LauncherStorageLayoutEngine EnsurePrepared(bool logWarnings)
        {
            LauncherStorageLayoutEngine current;
            lock (Sync)
            {
                if (engine == null) engine = CreateDefaultEngine();
                current = engine;
            }
            bool first = current.Prepare();
            if (first && logWarnings)
            {
                LogNewWarnings(current, 0);
            }
            return current;
        }

        private static void LogNewWarnings(LauncherStorageLayoutEngine current, int startIndex)
        {
            try
            {
                var items = current.Warnings;
                for (int i = Math.Max(0, startIndex); i < items.Count; i++)
                {
                    string warning = items[i] ?? "";
                    if (warning.Length == 0) continue;
                    DiagnosticsLog.Warn(DiagnosticsArea.Config, "数据目录迁移", "提示", warning, "");
                }
            }
            catch
            {
            }
        }

        private static LauncherStorageLayoutEngine CreateDefaultEngine()
        {
            string root = ComputeLauncherDirectory();
            string legacyFallback = ComputeLegacyFallbackDirectory();
            LauncherInstallationState state = LauncherInstallationState.Unconfirmed;
            try
            {
                string executable = Path.Combine(root, "Basalt控制台.exe");
                LauncherInstallationInspection inspection =
                    LauncherInstallDetector.Inspect(executable);
                if (inspection != null) state = inspection.State;
            }
            catch
            {
                state = LauncherInstallationState.Unconfirmed;
            }
            return new LauncherStorageLayoutEngine(root, legacyFallback, state, null, null);
        }

        internal static string ResolveExecutableDirectory(string executablePath = null)
        {
            string directory = "";
            try
            {
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    directory = Path.GetDirectoryName(Path.GetFullPath(executablePath.Trim().Trim('"')));
                }
            }
            catch
            {
                directory = "";
            }
            if (string.IsNullOrWhiteSpace(directory))
            {
                try
                {
                    var entry = System.Reflection.Assembly.GetEntryAssembly();
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.Location))
                    {
                        directory = Path.GetDirectoryName(Path.GetFullPath(entry.Location));
                    }
                }
                catch
                {
                    directory = "";
                }
            }
            if (string.IsNullOrWhiteSpace(directory))
            {
                directory = AppDomain.CurrentDomain.BaseDirectory;
            }
            if (string.IsNullOrWhiteSpace(directory))
            {
                directory = Environment.CurrentDirectory;
            }
            string full = Path.GetFullPath(directory);
            return full.Length > 3 ? full.TrimEnd('\\') : full;
        }

        /// <summary>
        /// Anchors Environment.CurrentDirectory to the executable directory at
        /// startup so Windows Run-key launches (which default to System32) never
        /// lose relative configs, docs or child-process paths.
        /// </summary>
        internal static bool NormalizeWorkingDirectory(string executablePath = null)
        {
            try
            {
                string dir = ResolveExecutableDirectory(executablePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    if (!string.Equals(
                            Environment.CurrentDirectory.TrimEnd('\\', '/'),
                            dir.TrimEnd('\\', '/'),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        Environment.CurrentDirectory = dir;
                    }
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static string ComputeLauncherDirectory()
        {
            return ResolveExecutableDirectory(null);
        }

        private static string ComputeLegacyFallbackDirectory()
        {
            try
            {
                string local = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                {
                    return Path.Combine(local, "Basalt");
                }
            }
            catch
            {
            }
            return Path.Combine(Path.GetTempPath(), "Basalt");
        }

        internal static string CustomModelsDirectoryOverride { get; set; }

        internal static string ReadModelsDirectory()
        {
            if (CustomModelsDirectoryOverride != null)
            {
                return CustomModelsDirectoryOverride;
            }
            return ReadValue(PathsReadPath, "models_dir");
        }

        internal static bool WriteModelsDirectory(string modelsDir)
        {
            string normalized = NormalizeConfiguredDirectory(modelsDir);
            return UpdateValues(PathsWritePath, new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>(
                    "models_dir", normalized)
            });
        }

        internal static string NormalizeConfiguredDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return "";
            }
            string trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return "";
            }
            try
            {
                string full = Path.GetFullPath(Path.IsPathRooted(trimmed)
                    ? trimmed
                    : Path.Combine(LauncherDirectory, trimmed));
                return full.Length > 3 ? full.TrimEnd('\\') : full;
            }
            catch
            {
                return trimmed;
            }
        }

        internal static string DefaultModelsDirectory(string root)
        {
            string safeRoot = string.IsNullOrWhiteSpace(root) ? "" : root;
            try
            {
                string lower = Path.Combine(safeRoot, "models");
                if (Directory.Exists(lower)) return lower;
                string upper = Path.Combine(safeRoot, "Models");
                if (Directory.Exists(upper)) return upper;
                return lower;
            }
            catch
            {
                return Path.Combine(safeRoot, "models");
            }
        }

        internal static string ResolveModelsDirectory(string root, string overrideDir, bool create)
        {
            string custom = NormalizeConfiguredDirectory(overrideDir);
            if (!string.IsNullOrWhiteSpace(custom))
            {
                if (create)
                {
                    try
                    {
                        if (!Directory.Exists(custom))
                        {
                            Directory.CreateDirectory(custom);
                        }
                    }
                    catch
                    {
                    }
                }
                return custom;
            }

            string fallback = DefaultModelsDirectory(root);
            if (create && !string.IsNullOrWhiteSpace(fallback))
            {
                try
                {
                    if (!Directory.Exists(fallback))
                    {
                        Directory.CreateDirectory(fallback);
                    }
                }
                catch
                {
                }
            }
            return fallback;
        }

        internal static bool CanWrite(string file)
        {
            return LauncherStorageLayoutEngine.CanWriteFileActual(file);
        }

        private static readonly object IniGate = new object();

        internal static string ReadValue(string file, string key)
        {
            lock (IniGate)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return "";
                    foreach (string raw in File.ReadAllLines(file))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                        int split = line.IndexOf('=');
                        if (split <= 0) continue;
                        if (string.Equals(line.Substring(0, split).Trim(), key,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            return line.Substring(split + 1).Trim();
                        }
                    }
                }
                catch
                {
                }
                return "";
            }
        }

        internal static bool WriteValue(string file, string key, string value)
        {
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(key))
                return false;
            return UpdateValues(file, new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>(
                    key, value ?? "")
            });
        }

        /// <summary>
        /// Replaces only the given keys and leaves every other line untouched.
        /// The old control panel rewrote the whole file, which silently deleted
        /// the per-model KV resident keys. Writes go through a same-directory
        /// temp file so a failed save cannot truncate the preferences.
        /// </summary>
        internal static bool UpdateValues(string file,
            System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string>> values)
        {
            if (string.IsNullOrWhiteSpace(file) || values == null) return false;
            lock (IniGate)
            {
                try
                {
                    string directory = Path.GetDirectoryName(file);
                    if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

                    var updates = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
                    var remaining = new System.Collections.Generic.Dictionary<string, string>(
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in values)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                        string key = pair.Key.Trim();
                        if (remaining.ContainsKey(key)) continue;
                        remaining[key] = pair.Value ?? "";
                        updates.Add(new System.Collections.Generic.KeyValuePair<string, string>(key, pair.Value ?? ""));
                    }
                    if (updates.Count == 0) return true;

                    // Preserve the original byte encoding (including BOM) and every
                    // untouched line. Migrated files keep their exact bytes until a
                    // normal user save, and normal saves never reserialize values.
                    string originalText = null;
                    System.Text.Encoding encoding = new System.Text.UTF8Encoding(false);
                    bool hasPreamble = false;
                    if (File.Exists(file))
                    {
                        byte[] originalBytes = File.ReadAllBytes(file);
                        originalText = DecodeIniText(originalBytes, out encoding, out hasPreamble);
                    }

                    var lines = new System.Collections.Generic.List<string>();
                    if (originalText != null)
                    {
                        using (var reader = new StringReader(originalText))
                        {
                            string item;
                            while ((item = reader.ReadLine()) != null) lines.Add(item);
                        }
                    }
                    for (int i = 0; i < lines.Count; i++)
                    {
                        string line = (lines[i] ?? "").Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                        int split = line.IndexOf('=');
                        if (split <= 0) continue;
                        string key = line.Substring(0, split).Trim();
                        string value;
                        if (!remaining.TryGetValue(key, out value)) continue;
                        // Preserve any surrounding spacing before/after the key.
                        string rawLine = lines[i] ?? "";
                        int rawSplit = rawLine.IndexOf('=');
                        string prefix = rawSplit > 0 ? rawLine.Substring(0, rawSplit + 1) : (key + "=");
                        lines[i] = prefix + value;
                        remaining.Remove(key);
                    }
                    foreach (var pair in updates)
                    {
                        if (remaining.ContainsKey(pair.Key))
                        {
                            lines.Add(pair.Key + "=" + pair.Value);
                            remaining.Remove(pair.Key);
                        }
                    }

                    bool useLfOnly = originalText != null &&
                        originalText.IndexOf("\r\n", StringComparison.Ordinal) < 0 &&
                        originalText.IndexOf('\n') >= 0;
                    string newline = useLfOnly ? "\n" : "\r\n";
                    string joined = string.Join(newline, lines.ToArray());
                    if (lines.Count > 0 || originalText == null) joined += newline;
                    byte[] output = encoding.GetBytes(joined);
                    if (hasPreamble)
                    {
                        byte[] preamble = encoding.GetPreamble();
                        if (preamble.Length > 0)
                        {
                            byte[] withPreamble = new byte[preamble.Length + output.Length];
                            Buffer.BlockCopy(preamble, 0, withPreamble, 0, preamble.Length);
                            Buffer.BlockCopy(output, 0, withPreamble, preamble.Length, output.Length);
                            output = withPreamble;
                        }
                    }

                    string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var stream = new FileStream(tmp, FileMode.CreateNew,
                            FileAccess.Write, FileShare.None))
                        {
                            stream.Write(output, 0, output.Length);
                            stream.Flush(true);
                        }
                        if (File.Exists(file))
                        {
                            try
                            {
                                File.Replace(tmp, file, null);
                            }
                            catch (PlatformNotSupportedException)
                            {
                                File.Copy(tmp, file, true);
                                File.Delete(tmp);
                            }
                            catch (IOException)
                            {
                                File.Copy(tmp, file, true);
                                File.Delete(tmp);
                            }
                        }
                        else
                        {
                            File.Move(tmp, file);
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static string DecodeIniText(byte[] bytes,
            out System.Text.Encoding encoding, out bool hasPreamble)
        {
            hasPreamble = false;
            encoding = new System.Text.UTF8Encoding(false);
            if (bytes == null || bytes.Length == 0) return "";
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                hasPreamble = true;
                encoding = new System.Text.UTF8Encoding(true);
                return new System.Text.UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                hasPreamble = true;
                encoding = new System.Text.UnicodeEncoding(false, true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                hasPreamble = true;
                encoding = new System.Text.UnicodeEncoding(true, true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            return encoding.GetString(bytes);
        }
    }
}