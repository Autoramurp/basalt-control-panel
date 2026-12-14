using System;
using System.IO;

namespace BasaltLauncher
{
    /// <summary>
    /// Preferences normally live next to the launcher. That fails when the
    /// launcher is unpacked into Program Files or a read-only USB stick, so a
    /// writable per-user copy under %LOCALAPPDATA%\Basalt is used instead.
    /// </summary>
    internal static class LauncherStorage
    {
        internal static string LauncherDirectory
        {
            get
            {
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                if (string.IsNullOrWhiteSpace(directory))
                {
                    directory = Environment.CurrentDirectory;
                }
                string full = Path.GetFullPath(directory);
                return full.Length > 3 ? full.TrimEnd('\\') : full;
            }
        }

        internal static string FallbackDirectory
        {
            get
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Basalt");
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

        internal static string PathsReadPath { get { return ChooseRead("launcher_paths.ini"); } }
        internal static string PathsWritePath { get { return ChooseWrite("launcher_paths.ini"); } }
        internal static string PrefsReadPath { get { return ChooseRead("control_prefs.ini"); } }
        internal static string PrefsWritePath { get { return ChooseWrite("control_prefs.ini"); } }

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

        private static string ChooseRead(string name)
        {
            string primary = Path.Combine(LauncherDirectory, name);
            string fallback = Path.Combine(FallbackDirectory, name);
            if (CanWrite(primary))
            {
                // The writable copy is authoritative. Only fall back when the
                // primary file does not exist yet (for example after moving the
                // launcher out of Program Files).
                return File.Exists(primary) || !File.Exists(fallback) ? primary : fallback;
            }
            return File.Exists(fallback) ? fallback : primary;
        }

        private static string ChooseWrite(string name)
        {
            string primary = Path.Combine(LauncherDirectory, name);
            if (CanWrite(primary)) return primary;
            return Path.Combine(FallbackDirectory, name);
        }

        internal static bool CanWrite(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    {
                    }
                }
                string directory = Path.GetDirectoryName(file);
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
                string probe = file + "." + Guid.NewGuid().ToString("N") + ".probe";
                try
                {
                    using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                    }
                }
                finally
                {
                    try { if (File.Exists(probe)) File.Delete(probe); } catch { }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string ReadValue(string file, string key)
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

                var lines = File.Exists(file)
                    ? new System.Collections.Generic.List<string>(File.ReadAllLines(file))
                    : new System.Collections.Generic.List<string>();
                for (int i = 0; i < lines.Count; i++)
                {
                    string line = (lines[i] ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split).Trim();
                    string value;
                    if (!remaining.TryGetValue(key, out value)) continue;
                    lines[i] = key + "=" + value;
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

                string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllLines(tmp, lines.ToArray(), new System.Text.UTF8Encoding(false));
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
}
