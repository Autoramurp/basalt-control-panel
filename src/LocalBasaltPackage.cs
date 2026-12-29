using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace BasaltLauncher
{
    /// <summary>
    /// A downloaded official Basalt ZIP that has not been extracted yet. The
    /// wizard accepts it in-place, so users do not have to unpack the archive
    /// by hand before choosing the folder.
    /// </summary>
    internal sealed class LocalBasaltPackage
    {
        private const string EngineSuffix = "bin/basalt.exe";
        internal static string LastRejectReason = "";

        internal readonly string ZipPath;
        internal readonly string RootPrefix;
        internal readonly string FileName;

        private LocalBasaltPackage(string zipPath, string rootPrefix)
        {
            ZipPath = zipPath;
            RootPrefix = rootPrefix ?? "";
            FileName = Path.GetFileName(zipPath);
        }

        internal static LocalBasaltPackage Find(string selected)
        {
            LastRejectReason = "";
            try
            {
                if (string.IsNullOrWhiteSpace(selected)) return null;
                string full = Path.GetFullPath(selected.Trim());
                if (File.Exists(full))
                {
                    return IsZip(full) ? Inspect(full) : null;
                }
                if (!Directory.Exists(full)) return null;

                var candidates = new List<string>();
                AddZips(full, candidates);
                foreach (string child in Directory.GetDirectories(full))
                {
                    AddZips(child, candidates);
                }

                var valid = new List<LocalBasaltPackage>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    LocalBasaltPackage package = Inspect(candidates[i]);
                    if (package == null) continue;
                    valid.Add(package);
                }
                if (valid.Count == 0)
                {
                    return null;
                }
                if (valid.Count > 1)
                {
                    // Never pick by file timestamp: several packages (or
                    // different channels) in one folder require an explicit
                    // "Import local ZIP" choice.
                    LastRejectReason = "目录中发现多个 Basalt ZIP 安装包，已停止自动选择；请点击“导入本地 Basalt.zip”直接选择要安装的压缩包。";
                    return null;
                }
                return valid[0];
            }
            catch
            {
                return null;
            }
        }

        internal string Destination(string selected)
        {
            string target;
            if (File.Exists(selected))
            {
                target = Path.GetDirectoryName(Path.GetFullPath(selected));
            }
            else
            {
                target = Path.GetFullPath(selected);
            }
            if (string.IsNullOrWhiteSpace(target))
            {
                throw new InvalidDataException("无法确定压缩包的解压目录。");
            }

            return target;
        }

        /// <summary>Stages a ZIP outside the target folder so validation cannot damage an existing installation.</summary>
        internal LocalBasaltStagedPackage Stage()
        {
            string staging = Path.Combine(Path.GetTempPath(),
                "BasaltImport-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                BasaltUpdater.ExtractZipSafely(ZipPath, staging);
                string root = RootPrefix.Length == 0
                    ? staging
                    : Path.Combine(staging, RootPrefix.Replace('/', Path.DirectorySeparatorChar));
                string stagedEngine = Path.Combine(root, "bin", "basalt.exe");
                if (!File.Exists(stagedEngine) ||
                    !RuntimeLayout.HasServer(root) ||
                    !File.Exists(RuntimeEnvironment.RequirementsPath(root)))
                {
                    throw new InvalidDataException("压缩包缺少 bin\\basalt.exe、serve 或 Python 依赖清单。");
                }
                WindowsArchitectureKind expected = WindowsArchitecture.CurrentOs;
                if (expected == WindowsArchitectureKind.X64 || expected == WindowsArchitectureKind.Arm64)
                {
                    WindowsArchitectureKind engineArch = WindowsArchitecture.PeArchitecture(stagedEngine);
                    if (engineArch != expected)
                    {
                        throw new InvalidDataException(
                            "压缩包内的 basalt.exe 架构为 " + WindowsArchitecture.Label(engineArch) +
                            "，与当前系统 " + WindowsArchitecture.Label(expected) + " 不匹配，已拒绝替换。");
                    }
                }
                return new LocalBasaltStagedPackage(staging, root);
            }
            catch
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                throw;
            }
        }

        /// <summary>Extracts directly into the selected directory, overwriting files with the same names.</summary>
        internal string Extract(string destination)
        {
            using (LocalBasaltStagedPackage staged = Stage())
            {
                return staged.Commit(destination);
            }
        }

        private static void AddZips(string folder, List<string> result)
        {
            try
            {
                foreach (string file in Directory.GetFiles(folder, "*.zip",
                    SearchOption.TopDirectoryOnly))
                {
                    result.Add(file);
                }
            }
            catch
            {
            }
        }

        private static bool IsZip(string path)
        {
            return string.Equals(Path.GetExtension(path), ".zip",
                StringComparison.OrdinalIgnoreCase);
        }

        private static LocalBasaltPackage Inspect(string zipPath)
        {
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    string engine = null;
                    ZipArchiveEntry engineEntry = null;
                    int bestDepth = int.MaxValue;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = Normalize(entry.FullName);
                        if (!name.EndsWith("/" + EngineSuffix, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(name, EngineSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        int depth = 0;
                        for (int i = 0; i < name.Length; i++)
                        {
                            if (name[i] == '/') depth++;
                        }
                        if (depth < bestDepth)
                        {
                            bestDepth = depth;
                            engine = name;
                            engineEntry = entry;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(engine) || engineEntry == null) return null;

                    WindowsArchitectureKind expected = WindowsArchitecture.CurrentOs;
                    if (expected == WindowsArchitectureKind.X64 ||
                        expected == WindowsArchitectureKind.Arm64)
                    {
                        WindowsArchitectureKind engineArch = WindowsArchitecture.PeArchitecture(
                            ReadEntryHeader(engineEntry, 65536));
                        if (engineArch != expected)
                        {
                            LastRejectReason = engineArch == WindowsArchitectureKind.Unknown
                                ? "所选 ZIP 中的 bin\\basalt.exe 不是有效的 Windows 可执行文件，无法确认架构。"
                                : "所选 ZIP 中的 basalt.exe 架构为 " +
                                  WindowsArchitecture.Label(engineArch) + "，当前系统是 " +
                                  WindowsArchitecture.Label(expected) + "，架构不匹配。";
                            return null;
                        }
                    }

                    string prefix = engine.Substring(0,
                        engine.Length - EngineSuffix.Length).TrimEnd('/');
                    bool hasServe = false;
                    bool hasRequirements = false;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = Normalize(entry.FullName);
                        string serve = string.IsNullOrWhiteSpace(prefix)
                            ? "serve/" : prefix + "/serve/";
                        string folder = prefix.Length == 0 ? "" : prefix + "/";
                        if (name.Equals(serve + "server.py", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(serve + "server/__main__.py", StringComparison.OrdinalIgnoreCase))
                            hasServe = true;
                        if (name.Equals(folder + "requirements.txt", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(folder + "requirements-windows.txt", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(folder + "pyproject.toml", StringComparison.OrdinalIgnoreCase))
                            hasRequirements = true;
                    }
                    if (!hasServe || !hasRequirements) return null;
                    return new LocalBasaltPackage(zipPath, prefix);
                }
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ReadEntryHeader(ZipArchiveEntry entry, int maxBytes)
        {
            try
            {
                using (Stream stream = entry.Open())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[4096];
                    int read;
                    while (memory.Length < maxBytes &&
                           (read = stream.Read(buffer, 0,
                               (int)Math.Min(buffer.Length, maxBytes - memory.Length))) > 0)
                    {
                        memory.Write(buffer, 0, read);
                    }
                    return memory.ToArray();
                }
            }
            catch
            {
                return new byte[0];
            }
        }

        private static string Normalize(string name)
        {
            string value = (name ?? "").Replace('\\', '/');
            while (value.StartsWith("./", StringComparison.Ordinal))
            {
                value = value.Substring(2);
            }
            return value.TrimStart('/');
        }
    }

    internal sealed class LocalBasaltStagedPackage : IDisposable
    {
        private static readonly string[] StaleRootMetadata =
        {
            EngineChannelDetector.SourceRecordName,
            "basalt-channel.txt", ".basalt-channel", "ENGINE_CHANNEL", "version-rtx40.txt", "version-rtx30.txt"
        };

        private string stagingDirectory;
        internal string Root { get; private set; }

        internal LocalBasaltStagedPackage(string stagingDirectory, string root)
        {
            this.stagingDirectory = stagingDirectory;
            Root = root;
        }

        /// <summary>
        /// Copies the staged package into the target directory, overwriting
        /// package-owned files while leaving models, virtual environments and
        /// user configuration intact. On failure every replaced entry is
        /// restored from the backup folder.
        /// </summary>
        internal string Commit(string destination)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new InvalidDataException("无法确定压缩包的解压目录。");
            }
            string dest = Path.GetFullPath(destination.Trim().Trim('"'));
            if (File.Exists(dest))
            {
                throw new IOException("目标路径是一个文件，无法作为目录解压：" + dest);
            }
            string trimmed = dest.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 2 && trimmed[1] == ':') trimmed += Path.DirectorySeparatorChar;
            dest = trimmed;

            Directory.CreateDirectory(dest);
            string backup = Path.Combine(dest,
                ".basalt-import-backup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backup);
            var installed = new List<string>();
            var saved = new List<string>();
            try
            {
                for (int i = 0; i < StaleRootMetadata.Length; i++)
                {
                    string metadata = StaleRootMetadata[i];
                    if (File.Exists(Path.Combine(Root, metadata)) ||
                        Directory.Exists(Path.Combine(Root, metadata)))
                    {
                        continue;
                    }
                    string existing = Path.Combine(dest, metadata);
                    if (!File.Exists(existing) && !Directory.Exists(existing)) continue;
                    MoveEntry(existing, Path.Combine(backup, metadata));
                    saved.Add(metadata);
                }

                foreach (string entry in Directory.GetFileSystemEntries(Root))
                {
                    string name = Path.GetFileName(entry);
                    if (string.IsNullOrEmpty(name)) continue;
                    string target = Path.Combine(dest, name);
                    bool hadExisting = File.Exists(target) || Directory.Exists(target);
                    if (hadExisting)
                    {
                        MoveEntry(target, Path.Combine(backup, name));
                        saved.Add(name);
                    }
                    try
                    {
                        CopyEntry(entry, target);
                    }
                    catch
                    {
                        RemoveEntry(target);
                        if (hadExisting)
                        {
                            MoveEntry(Path.Combine(backup, name), target);
                            saved.Remove(name);
                        }
                        throw;
                    }
                    installed.Add(name);
                    if (string.Equals(name, "data", StringComparison.OrdinalIgnoreCase) &&
                        hadExisting && Directory.Exists(target))
                    {
                        string oldData = Path.Combine(backup, name);
                        if (Directory.Exists(oldData)) MergeMissing(oldData, target);
                    }
                }

                try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { }
                return dest;
            }
            catch
            {
                for (int i = installed.Count - 1; i >= 0; i--)
                {
                    try { RemoveEntry(Path.Combine(dest, installed[i])); } catch { }
                }
                for (int i = saved.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        string source = Path.Combine(backup, saved[i]);
                        string target = Path.Combine(dest, saved[i]);
                        if (!File.Exists(source) && !Directory.Exists(source)) continue;
                        RemoveEntry(target);
                        MoveEntry(source, target);
                    }
                    catch
                    {
                    }
                }
                try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { }
                throw;
            }
        }

        private static void CopyEntry(string source, string destination)
        {
            if (File.Exists(source))
            {
                string parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(source, destination, true);
                return;
            }
            if (!Directory.Exists(source)) return;
            Directory.CreateDirectory(destination);
            string[] dirs = Directory.GetDirectories(source, "*", SearchOption.AllDirectories);
            for (int i = 0; i < dirs.Length; i++)
            {
                string relative = dirs[i].Substring(source.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                Directory.CreateDirectory(Path.Combine(destination, relative));
            }
            string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string relative = files[i].Substring(source.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string target = Path.Combine(destination, relative);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(files[i], target, true);
            }
        }

        private static void MergeMissing(string source, string destination)
        {
            if (!Directory.Exists(source)) return;
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(source.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string target = Path.Combine(destination, relative);
                if (File.Exists(target)) continue;
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, target, true);
            }
        }

        private static void RemoveEntry(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static void MoveEntry(string from, string to)
        {
            string parent = Path.GetDirectoryName(to);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(from)) Directory.Move(from, to);
                    else if (File.Exists(from)) File.Move(from, to);
                    return;
                }
                catch (IOException)
                {
                    if (attempt >= 10) throw;
                    System.Threading.Thread.Sleep(150);
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt >= 10) throw;
                    System.Threading.Thread.Sleep(150);
                }
            }
        }

        public void Dispose()
        {
            string staging = stagingDirectory;
            stagingDirectory = null;
            if (string.IsNullOrWhiteSpace(staging)) return;
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }
    }
}
