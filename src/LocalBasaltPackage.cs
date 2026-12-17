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
                    LastRejectReason = "目录中发现多个 Basalt ZIP 安装包，已停止自动选择；请点击“导入本地 ZIP”直接选择要安装的压缩包。";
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

        /// <summary>Actual folder that Extract will create under destination (before collision suffixing).</summary>
        internal string PredictExtractPath(string destination)
        {
            string dest = Path.GetFullPath(destination);
            string name;
            if (RootPrefix.Length == 0)
            {
                name = Path.GetFileNameWithoutExtension(ZipPath);
            }
            else
            {
                string trimmed = RootPrefix.Replace('/', Path.DirectorySeparatorChar)
                    .TrimEnd(Path.DirectorySeparatorChar);
                name = Path.GetFileName(trimmed);
            }
            if (string.IsNullOrWhiteSpace(name)) name = "Basalt";
            string target = Path.Combine(dest, name);
            int suffix = 2;
            while (Directory.Exists(target) || File.Exists(target))
            {
                target = Path.Combine(dest, name + "-" + suffix++);
            }
            return target;
        }

        internal string Extract(string destination)
        {
            Directory.CreateDirectory(destination);
            string staging = Path.Combine(destination, ".basalt-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                BasaltUpdater.ExtractZipSafely(ZipPath, staging);
                string root = Path.Combine(staging, RootPrefix.Replace('/', Path.DirectorySeparatorChar));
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

                string name = RootPrefix.Length == 0
                    ? Path.GetFileNameWithoutExtension(ZipPath)
                    : Path.GetFileName(root);
                if (string.IsNullOrWhiteSpace(name)) name = "Basalt";
                string target = Path.Combine(destination, name);
                int suffix = 2;
                while (Directory.Exists(target) || File.Exists(target))
                {
                    target = Path.Combine(destination, name + "-" + suffix++);
                }
                Directory.Move(root, target);
                return target;
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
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
}
