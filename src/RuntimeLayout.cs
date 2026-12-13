using System;
using System.Collections.Generic;
using System.IO;

namespace BasaltLauncher
{
    internal static class RuntimeLayout
    {
        internal static string Engine(string root)
        {
            string standard = Path.Combine(root, "bin", "basalt.exe");
            if (File.Exists(standard)) return standard;
            string flat = Path.Combine(root, "basalt.exe");
            return File.Exists(flat) ? flat : standard;
        }

        internal static bool HasServer(string root)
        {
            return File.Exists(Path.Combine(root, "serve", "server.py")) ||
                File.Exists(Path.Combine(root, "serve", "server", "__main__.py"));
        }

        internal static bool IsRoot(string path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) &&
                    HasServer(path) && File.Exists(Engine(path));
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (IOException) { return false; }
        }

        private static readonly HashSet<string> Skip = new HashSet<string>(
            new[] { "models", ".venv", "venv", ".git", ".basalt-runtime", "node_modules",
                "updates", "__pycache__", "site-packages" }, StringComparer.OrdinalIgnoreCase);

        // Only return a unique match. Never pick a deployment by its folder name.
        internal static string Find(string selected, out bool ambiguous)
        {
            ambiguous = false;
            if (string.IsNullOrWhiteSpace(selected)) return null;
            try
            {
                string full = Path.GetFullPath(selected.Trim().Trim('"'));
                if (File.Exists(full) && string.Equals(Path.GetFileName(full), "basalt.exe",
                    StringComparison.OrdinalIgnoreCase)) full = Path.GetDirectoryName(full);
                if (!Directory.Exists(full)) return null;
                var start = new DirectoryInfo(full);
                if (IsRoot(start.FullName)) return start.FullName;
                for (var p = start.Parent; p != null; p = p.Parent)
                    if (IsRoot(p.FullName)) return p.FullName;
                if (start.Parent == null) return null;

                var queue = new Queue<DirectoryInfo>();
                queue.Enqueue(start);
                string match = null;
                int remaining = 512;
                for (int level = 0; level < 6 && queue.Count > 0; level++)
                {
                    for (int count = queue.Count; count > 0; count--)
                    {
                        var dir = queue.Dequeue();
                        try
                        {
                            foreach (var child in dir.EnumerateDirectories())
                            {
                                if (--remaining < 0) { ambiguous = true; return null; }
                                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                                if (IsRoot(child.FullName))
                                {
                                    if (match != null) { ambiguous = true; return null; }
                                    match = child.FullName;
                                }
                                else if (!Skip.Contains(child.Name)) queue.Enqueue(child);
                            }
                        }
                        catch (UnauthorizedAccessException) { }
                        catch (IOException) { }
                    }
                }
                return match;
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }
    }
}
