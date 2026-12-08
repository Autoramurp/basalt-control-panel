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
            try
            {
                if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(key)) return false;
                string directory = Path.GetDirectoryName(file);
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

                var lines = File.Exists(file)
                    ? new System.Collections.Generic.List<string>(File.ReadAllLines(file))
                    : new System.Collections.Generic.List<string>();
                bool replaced = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string line = (lines[i] ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    if (!string.Equals(line.Substring(0, split).Trim(), key,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    lines[i] = key + "=" + (value ?? "");
                    replaced = true;
                    break;
                }
                if (!replaced) lines.Add(key + "=" + (value ?? ""));
                File.WriteAllLines(file, lines.ToArray());
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
