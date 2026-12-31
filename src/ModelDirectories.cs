using System;
using System.Collections.Generic;

namespace BasaltLauncher
{
    /// <summary>
    /// Central path policy for model discovery:
    /// - one primary folder (downloads, updates, offline bundles)
    /// - optional read-only extra scan folders
    /// The returned list always keeps the primary folder first.
    /// </summary>
    internal static class ModelDirectories
    {
        internal const string ExtraDirectoriesKey = "models_extra_dirs";
        private const char Separator = '|';

        internal static List<string> ReadExtraDirectories()
        {
            var result = new List<string>();
            try
            {
                string raw = LauncherStorage.ReadValue(
                    LauncherStorage.PathsReadPath, ExtraDirectoriesKey);
                if (string.IsNullOrWhiteSpace(raw)) return result;
                foreach (string part in raw.Split(new[] { Separator },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    string normalized = LauncherStorage.NormalizeConfiguredDirectory(part);
                    if (string.IsNullOrWhiteSpace(normalized)) continue;
                    if (!ContainsPath(result, normalized)) result.Add(normalized);
                }
            }
            catch
            {
            }
            return result;
        }

        internal static bool WriteExtraDirectories(IEnumerable<string> directories)
        {
            List<string> normalized = NormalizeList(directories);
            return LauncherStorage.UpdateValues(LauncherStorage.PathsWritePath, new[]
            {
                new KeyValuePair<string, string>(ExtraDirectoriesKey,
                    string.Join(Separator.ToString(), normalized))
            });
        }

        internal static List<string> NormalizeList(IEnumerable<string> directories)
        {
            var result = new List<string>();
            if (directories == null) return result;
            foreach (string directory in directories)
            {
                string normalized = LauncherStorage.NormalizeConfiguredDirectory(directory);
                if (string.IsNullOrWhiteSpace(normalized)) continue;
                if (!ContainsPath(result, normalized)) result.Add(normalized);
            }
            return result;
        }

        internal static List<string> GetScanFolders(string root, string customPrimaryDir,
            bool createPrimary)
        {
            string configured = customPrimaryDir == null
                ? LauncherStorage.ReadModelsDirectory()
                : customPrimaryDir;
            string primary = LauncherStorage.ResolveModelsDirectory(root, configured, createPrimary);
            return BuildScanList(primary, ReadExtraDirectories());
        }

        internal static List<string> GetScanFoldersForPrimary(string primaryFolder)
        {
            string primary = LauncherStorage.NormalizeConfiguredDirectory(primaryFolder);
            return BuildScanList(primary, ReadExtraDirectories());
        }

        internal static List<string> BuildScanList(string primaryFolder,
            IEnumerable<string> extraDirectories)
        {
            var result = new List<string>();
            string primary = LauncherStorage.NormalizeConfiguredDirectory(primaryFolder);
            if (!string.IsNullOrWhiteSpace(primary)) result.Add(primary);
            if (extraDirectories != null)
            {
                foreach (string directory in extraDirectories)
                {
                    string normalized = LauncherStorage.NormalizeConfiguredDirectory(directory);
                    if (string.IsNullOrWhiteSpace(normalized)) continue;
                    if (ContainsPath(result, normalized)) continue;
                    result.Add(normalized);
                }
            }
            return result;
        }

        internal static bool ContainsPath(IList<string> directories, string candidate)
        {
            string normalized = LauncherStorage.NormalizeConfiguredDirectory(candidate);
            if (string.IsNullOrWhiteSpace(normalized)) return false;
            for (int i = 0; i < directories.Count; i++)
            {
                if (string.Equals(
                        LauncherStorage.NormalizeConfiguredDirectory(directories[i]),
                        normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
