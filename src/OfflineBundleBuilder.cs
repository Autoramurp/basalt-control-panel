using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class OfflineBundleBuildSpec
    {
        internal WindowsArchitectureKind TargetArchitecture = WindowsArchitectureKind.X64;
        internal string TargetGpuSummary = "";
        internal EngineChannelKind EngineChannel = EngineChannelKind.OfficialBlackwell;
        internal string EngineTag = "";
        internal string OutputDirectory = "";
        internal bool ExportAsZip;
        internal bool IncludeModels;
        internal List<string> SelectedModelPaths = new List<string>();
        internal string LauncherExecutablePath = "";
    }

    internal sealed class OfflineBundleBuildProgress
    {
        internal int Step;
        internal int TotalSteps = 8;
        internal int Percent;
        internal string Message = "";
        internal string Detail = "";
    }

    internal sealed class OfflineBundleBuildResult
    {
        internal bool Success;
        internal string BundleDirectory = "";
        internal string ArchivePath = "";
        internal string ManifestPath = "";
        internal int FileCount;
        internal long TotalBytes;
        internal OfflineBundleProvenance Provenance = OfflineBundleProvenance.CustomUnverified;
        internal string Error = "";
    }

    internal static class OfflineBundleBuilder
    {
        internal const string DefaultFolderName = "Basalt-Offline";

        // Test seams for end-to-end local bundle creation without external internet access.
        internal static Func<OfflineBundleBuildSpec, CancellationToken, string> EngineArchiveProviderForTests { get; set; }
        internal static Func<OfflineBundleBuildSpec, CancellationToken, string[]> RuntimeFilesProviderForTests { get; set; }
        internal static Func<OfflineBundleBuildSpec, string, CancellationToken, List<string>> WheelsProviderForTests { get; set; }

        internal static bool ValidateSpec(OfflineBundleBuildSpec spec, out string error)
        {
            error = "";
            if (spec == null)
            {
                error = UiLanguage.T("构建参数为空。", "Build spec is empty.");
                return false;
            }
            if (spec.TargetArchitecture != WindowsArchitectureKind.X64 &&
                spec.TargetArchitecture != WindowsArchitectureKind.Arm64)
            {
                error = UiLanguage.T("目标架构仅支持 Windows x64 或 Windows ARM64。",
                    "Target architecture must be Windows x64 or Windows ARM64.");
                return false;
            }
            if (spec.EngineChannel == EngineChannelKind.Unknown)
            {
                error = UiLanguage.T("请选择有效的引擎渠道。", "Choose a valid engine channel.");
                return false;
            }
            if (spec.TargetArchitecture == WindowsArchitectureKind.Arm64 &&
                EngineChannelSnapshot.IsCommunityKind(spec.EngineChannel))
            {
                error = UiLanguage.T("Windows ARM64 仅支持官方 Basalt 渠道，不支持社区渠道。",
                    "Windows ARM64 only supports the official Basalt channel.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(spec.OutputDirectory))
            {
                error = UiLanguage.T("请选择输出目录。", "Choose an output directory.");
                return false;
            }
            string outFull;
            try { outFull = Path.GetFullPath(spec.OutputDirectory); }
            catch
            {
                error = UiLanguage.T("输出目录路径无效。", "Output directory path is invalid.");
                return false;
            }
            if (OfflinePathGuard.HasReparsePointInAncestors(
                spec.ExportAsZip && outFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? (Path.GetDirectoryName(outFull) ?? outFull)
                    : outFull))
            {
                error = UiLanguage.T("输出目录位于符号链接或联接点下，请改用普通目录。",
                    "Output directory is under a symlink/junction; choose a regular folder.");
                return false;
            }
            if (spec.IncludeModels && spec.SelectedModelPaths != null && spec.SelectedModelPaths.Count > 0)
            {
                var sizes = new List<long>();
                for (int i = 0; i < spec.SelectedModelPaths.Count; i++)
                {
                    string mp = spec.SelectedModelPaths[i];
                    if (string.IsNullOrWhiteSpace(mp) || !File.Exists(mp)) continue;
                    foreach (string part in ExpandModelParts(mp))
                    {
                        try { sizes.Add(new FileInfo(part).Length); }
                        catch { }
                    }
                }
                if (!OfflinePathGuard.CheckFat32Limit(outFull, sizes, out error))
                {
                    return false;
                }
            }
            return true;
        }

        internal static string ResolveFinalBundleDir(string outputDirectory)
        {
            string full = Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(full);
            if (string.Equals(name, DefaultFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }
            if (Directory.Exists(full))
            {
                string[] entries = Directory.GetFileSystemEntries(full);
                if (entries.Length == 0) return full;
            }
            return Path.Combine(full, DefaultFolderName);
        }

        internal static string ResolveFinalArchivePath(string outputPath, OfflineBundleManifest manifest)
        {
            string full = Path.GetFullPath(outputPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }
            return Path.Combine(full, ArchiveName(manifest.TargetArchitecture,
                EngineChannelSnapshot.ParseKey(manifest.EngineChannel), manifest.EngineTag, manifest.IncludesModels));
        }

        internal static string ArchiveName(string architecture, EngineChannelKind channel, string tag, bool models)
        {
            bool arm = string.Equals(architecture, "arm64", StringComparison.OrdinalIgnoreCase);
            string target;
            switch (channel)
            {
                case EngineChannelKind.OfficialBlackwell: target = arm ? "Blackwell-Official" : "RTX50-Official"; break;
                case EngineChannelKind.BasaltAmpere: target = "RTX30-Ampere"; break;
                case EngineChannelKind.BasaltAmpereNext: target = "RTX30+40-Ampere-Next"; break;
                case EngineChannelKind.BasaltAda: target = "RTX40-Ada"; break;
                case EngineChannelKind.BasaltRtx40: target = "RTX40"; break;
                default: throw new ArgumentException("Unknown offline bundle channel", "channel");
            }
            string version = SanitizeFileNameToken(CommunityUpdates.ShortDisplayTag(channel, tag));
            if (version.Length == 0) version = "Auto";
            else if (char.IsDigit(version[0])) version = "v" + version;
            return "Basalt-" + target + "-Offline-" + (arm ? "arm64" : "x64") + "-" +
                version + (models ? "-Models" : "") + ".zip";
        }

        // File.Move never overwrites another build, even when two builders finish together.
        internal static string CommitArchive(string tempZip, string requested)
        {
            string candidate = requested;
            for (int n = 2; ; n++)
            {
                try
                {
                    File.Move(tempZip, candidate);
                    return candidate;
                }
                catch (IOException)
                {
                    if (!File.Exists(candidate) && !Directory.Exists(candidate)) throw;
                    candidate = Path.ChangeExtension(requested, null) + " (" +
                        n.ToString(CultureInfo.InvariantCulture) + ").zip";
                }
            }
        }

        private static string SanitizeFileNameToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_') sb.Append(c);
            }
            return sb.ToString();
        }

        internal static string PythonPlatformFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
        }

        internal static string ArchitectureKey(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64 ? "arm64" : "x64";
        }

        internal static string DefaultDriverRequirement(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? "NVIDIA R616+ (CUDA 13.5, RTX Spark sm_121)"
                : "NVIDIA R580+ (CUDA 13.0)";
        }

        internal static string DefaultGpuSummary(WindowsArchitectureKind arch, EngineChannelKind channel)
        {
            if (arch == WindowsArchitectureKind.Arm64) return "NVIDIA Blackwell (sm_121 / ARM64)";
            if (channel == EngineChannelKind.BasaltAda) return "RTX 40 Series (Ada sm_89)";
            if (channel == EngineChannelKind.BasaltRtx40) return "RTX 40 Series (Ada sm_89)";
            if (channel == EngineChannelKind.BasaltAmpere) return "RTX 30 Series (Ampere sm_86)";
            if (channel == EngineChannelKind.BasaltAmpereNext) return "RTX 30/40 Series (sm_86 / sm_89)";
            return "RTX 50 / Blackwell (sm_120)";
        }

        internal static List<string> ExpandModelParts(string primaryPath)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(primaryPath) || !File.Exists(primaryPath)) return result;
            string full = Path.GetFullPath(primaryPath);
            result.Add(full);
            string dir = Path.GetDirectoryName(full);
            string name = Path.GetFileName(full);
            try
            {
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    foreach (string candidate in Directory.GetFiles(dir, name + ".part*", SearchOption.TopDirectoryOnly))
                    {
                        string cf = Path.GetFullPath(candidate);
                        if (!result.Contains(cf)) result.Add(cf);
                    }
                    // Also handle split model shards named like foo-00001-of-00002.basalt
                    int ofIdx = name.IndexOf("-of-", StringComparison.OrdinalIgnoreCase);
                    if (ofIdx > 6 && name.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase))
                    {
                        int dash = name.LastIndexOf('-', ofIdx - 1);
                        if (dash > 0)
                        {
                            string prefix = name.Substring(0, dash + 1);
                            string suffix = name.Substring(ofIdx);
                            foreach (string candidate in Directory.GetFiles(dir, prefix + "*" + suffix, SearchOption.TopDirectoryOnly))
                            {
                                string cf = Path.GetFullPath(candidate);
                                if (!result.Contains(cf)) result.Add(cf);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        internal static OfflineBundleBuildResult Build(OfflineBundleBuildSpec spec,
            Action<OfflineBundleBuildProgress> progress, CancellationToken cancel)
        {
            var result = new OfflineBundleBuildResult();
            string validationError;
            if (!ValidateSpec(spec, out validationError))
            {
                result.Error = validationError;
                return result;
            }
            bool useMocks = EngineArchiveProviderForTests != null &&
                RuntimeFilesProviderForTests != null && WheelsProviderForTests != null;
            if (!useMocks && OfflineMode.IsEnabled)
            {
                result.Error = UiLanguage.T(
                    "当前已开启离线模式。制作离线部署包需要在联网电脑上关闭离线模式后执行。",
                    "Offline mode is enabled. Disable offline mode on an online PC to build an offline bundle.");
                return result;
            }

            string finalDir = spec.ExportAsZip ? "" : ResolveFinalBundleDir(spec.OutputDirectory);
            string finalParent = spec.ExportAsZip
                ? (spec.OutputDirectory.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(Path.GetFullPath(spec.OutputDirectory))
                    : Path.GetFullPath(spec.OutputDirectory))
                : Path.GetDirectoryName(finalDir);
            if (!string.IsNullOrWhiteSpace(finalParent)) Directory.CreateDirectory(finalParent);
            string staging = Path.Combine(finalParent ?? Path.GetTempPath(),
                ".basalt-offline-staging-" + Guid.NewGuid().ToString("N"));
            string reqTemp = Path.Combine(Path.GetTempPath(),
                "basalt-offline-req-" + Guid.NewGuid().ToString("N"));
            string tempZip = null;

            try
            {
                Directory.CreateDirectory(staging);
                Directory.CreateDirectory(Path.Combine(staging, "launcher"));
                Directory.CreateDirectory(Path.Combine(staging, "engine"));
                Directory.CreateDirectory(Path.Combine(staging, "runtime"));
                Directory.CreateDirectory(Path.Combine(staging, "wheels"));

                var manifest = new OfflineBundleManifest();
                manifest.SchemaVersion = OfflineBundleManifest.CurrentSchemaVersion;
                manifest.CreatedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                manifest.ConsoleVersion = LauncherUpdateChecker.CurrentVersion;
                manifest.MinConsoleVersion = "3.1.31";
                manifest.TargetArchitecture = ArchitectureKey(spec.TargetArchitecture);
                manifest.TargetGpuSummary = string.IsNullOrWhiteSpace(spec.TargetGpuSummary)
                    ? DefaultGpuSummary(spec.TargetArchitecture, spec.EngineChannel)
                    : spec.TargetGpuSummary.Trim();
                manifest.EngineChannel = EngineChannelSnapshot.KindKey(spec.EngineChannel);
                manifest.DriverRequirement = DefaultDriverRequirement(spec.TargetArchitecture);
                manifest.UvVersion = RuntimeEnvironment.UvVersion;
                manifest.PythonVersion = "3.13";
                manifest.IncludesModels = spec.IncludeModels && spec.SelectedModelPaths != null && spec.SelectedModelPaths.Count > 0;

                // Step 1: launcher copy + offline entry script + guide
                Report(progress, 1, 5, UiLanguage.T("正在准备控制台程序与离线启动入口…", "Staging launcher and offline entry…"), "");
                cancel.ThrowIfCancellationRequested();
                StageLauncherFiles(spec, staging, manifest);

                // Step 2: Engine archive (+ official signed manifest when applicable)
                Report(progress, 2, 18, UiLanguage.T("正在收集目标引擎压缩包…", "Collecting target engine archive…"), "");
                cancel.ThrowIfCancellationRequested();
                string engineZipPath;
                StageEngineFiles(spec, staging, manifest, progress, cancel, out engineZipPath);

                // Step 3: Extract dependency manifests from engine ZIP (never execute target binaries)
                Report(progress, 3, 35, UiLanguage.T("正在提取引擎依赖清单…", "Extracting dependency manifests…"), "");
                cancel.ThrowIfCancellationRequested();
                Directory.CreateDirectory(reqTemp);
                string reqFile = ExtractDependencyManifest(engineZipPath, reqTemp);

                // Step 4: Target runtime installers (uv wheel, python standalone tar.gz, vc_redist)
                Report(progress, 4, 45, UiLanguage.T("正在收集目标平台运行库（uv / Python / VC++）…", "Collecting target runtime archives…"), "");
                cancel.ThrowIfCancellationRequested();
                string hostUvExe = useMocks ? "" : RuntimeEnvironment.EnsureHostUv(null, cancel);
                StageRuntimeFiles(spec, hostUvExe, staging, manifest, progress, cancel);

                // Step 5: Resolve & download all direct + transitive + CUDA wheels (pure wheel only)
                Report(progress, 5, 62, UiLanguage.T("正在解析并下载目标平台依赖 wheel…", "Resolving and downloading target wheels…"), "");
                cancel.ThrowIfCancellationRequested();
                StageWheels(spec, hostUvExe, reqFile, staging, manifest, progress, cancel);

                // Step 6: Optional models (default off)
                if (spec.IncludeModels && spec.SelectedModelPaths != null && spec.SelectedModelPaths.Count > 0)
                {
                    Report(progress, 6, 82, UiLanguage.T("正在复制所选模型文件…", "Copying selected model files…"), "");
                    cancel.ThrowIfCancellationRequested();
                    StageModels(spec, staging, manifest, cancel);
                }
                else
                {
                    Report(progress, 6, 88, UiLanguage.T("未勾选随包模型，跳过模型复制…", "Skipping models (none selected)…"), "");
                }

                // Step 7: Write bilingual instructions and finalize manifest with integrity audit
                Report(progress, 7, 94, UiLanguage.T("正在生成离线部署说明与清单校验…", "Generating instructions and verifying manifest…"), "");
                cancel.ThrowIfCancellationRequested();
                string instructionsPath = Path.Combine(staging, "instructions.txt");
                File.WriteAllText(instructionsPath, BuildInstructions(manifest), new UTF8Encoding(false));
                AddManifestFile(manifest, staging, "instructions.txt", OfflineBundleFileRole.Instructions, true);

                // Final safety & integrity sweep over manifest entries
                long totalBytes = 0;
                for (int i = 0; i < manifest.Files.Count; i++)
                {
                    OfflineBundleFileEntry entry = manifest.Files[i];
                    if (OfflinePathGuard.IsSensitiveOrForbiddenFile(entry.Path))
                    {
                        throw new InvalidDataException("检测到禁止打包的本机/私密文件：" + entry.Path);
                    }
                    string abs = OfflinePathGuard.SafeCombine(staging, entry.Path);
                    if (!File.Exists(abs))
                    {
                        throw new FileNotFoundException("打包文件缺失：" + entry.Path, abs);
                    }
                    totalBytes += entry.Size;
                }

                string manifestJson = manifest.ToJson();
                // Verify round-trip parse before commit
                OfflineBundleManifest parsed;
                string parseErr;
                if (!OfflineBundleManifest.TryParse(manifestJson, out parsed, out parseErr))
                {
                    throw new InvalidDataException("生成的 manifest.json 校验失败：" + parseErr);
                }
                File.WriteAllText(Path.Combine(staging, OfflineBundleManifest.FileName),
                    manifestJson, new UTF8Encoding(false));

                // Step 8: Atomic commit to final directory or ZIP archive
                if (spec.ExportAsZip)
                {
                    string finalZipPath = ResolveFinalArchivePath(spec.OutputDirectory, manifest);
                    string zipParent = Path.GetDirectoryName(finalZipPath);
                    if (!string.IsNullOrWhiteSpace(zipParent)) Directory.CreateDirectory(zipParent);
                    tempZip = finalZipPath + ".tmp-" + Guid.NewGuid().ToString("N");
                    Report(progress, 8, 95, UiLanguage.T("正在打包离线部署压缩包…", "Packing offline bundle ZIP…"),
                        Path.GetFileName(finalZipPath));
                    PackStagingToZip(staging, tempZip, progress, cancel);
                    finalZipPath = CommitArchive(tempZip, finalZipPath);
                    tempZip = null;

                    long zipBytes = 0;
                    try { zipBytes = new FileInfo(finalZipPath).Length; } catch { zipBytes = totalBytes; }
                    Report(progress, 8, 100, UiLanguage.T("离线部署压缩包制作完成", "Offline bundle ZIP complete"),
                        Path.GetFileName(finalZipPath));
                    result.Success = true;
                    result.ArchivePath = finalZipPath;
                    result.BundleDirectory = zipParent ?? "";
                    result.ManifestPath = "";
                    result.FileCount = manifest.Files.Count;
                    result.TotalBytes = zipBytes;
                    result.Provenance = manifest.ParseProvenance();
                    return result;
                }
                else
                {
                    Report(progress, 8, 98, UiLanguage.T("正在提交离线部署包…", "Committing offline bundle…"), finalDir);
                    CommitStagingDirectory(staging, finalDir);
                    staging = null;

                    Report(progress, 8, 100, UiLanguage.T("离线部署包制作完成", "Offline bundle complete"), finalDir);
                    result.Success = true;
                    result.BundleDirectory = finalDir;
                    result.ManifestPath = Path.Combine(finalDir, OfflineBundleManifest.FileName);
                    result.FileCount = manifest.Files.Count;
                    result.TotalBytes = totalBytes;
                    result.Provenance = manifest.ParseProvenance();
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                result.Error = UiLanguage.T("已取消制作离线部署包。", "Offline bundle build cancelled.");
                return result;
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Error(DiagnosticsArea.Environment, "制作离线部署包", "构建失败", ex.Message, ex.ToString());
                result.Error = ex.Message;
                return result;
            }
            finally
            {
                DeleteDirectoryQuiet(reqTemp);
                if (!string.IsNullOrWhiteSpace(tempZip))
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                }
                if (!string.IsNullOrWhiteSpace(staging)) DeleteDirectoryQuiet(staging);
            }
        }

        private static void PackStagingToZip(string stagingDir, string zipPath,
            Action<OfflineBundleBuildProgress> progress, CancellationToken cancel)
        {
            string fullStaging = Path.GetFullPath(stagingDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string[] files = Directory.GetFiles(fullStaging, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, false, Encoding.UTF8))
            {
                for (int i = 0; i < files.Length; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    string file = files[i];
                    string rel = file.Substring(fullStaging.Length + 1).Replace('\\', '/');
                    // Store mode (NoCompression): engine zip, wheels, python tar.gz, vc_redist, and .basalt
                    // models are already compressed/incompressible; Store avoids wasting minutes on CPU and
                    // supports ZIP64 seamlessly for multi-GB bundles.
                    ZipArchiveEntry entry = archive.CreateEntry(rel, CompressionLevel.NoCompression);
                    using (var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var dst = entry.Open())
                    {
                        byte[] buf = new byte[1024 * 1024];
                        int read;
                        while ((read = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            dst.Write(buf, 0, read);
                        }
                    }
                    int pct = 95 + (int)Math.Round(4.0 * (i + 1) / Math.Max(1, files.Length));
                    Report(progress, 8, Math.Min(99, pct),
                        UiLanguage.T("正在打包离线部署压缩包…", "Packing offline bundle ZIP…"), rel);
                }
            }
        }

        // A reflection-only assembly identity can only be loaded once per AppDomain.
        // Isolate each check so a renamed builder or a newer binary cannot reuse a prior result.
        internal static bool IsReleaseLauncher(string path)
        {
            AppDomain inspection = null;
            try
            {
                var host = typeof(OfflineBundleBuilder).Assembly;
                inspection = AppDomain.CreateDomain("OfflineLauncherCheck", null,
                    new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(host.Location) });
                inspection.SetData("path", Path.GetFullPath(path));
                inspection.DoCallBack(InspectLauncher);
                return object.Equals(inspection.GetData("valid"), true);
            }
            catch (Exception) { return false; }
            finally { if (inspection != null) AppDomain.Unload(inspection); }
        }

        private static void InspectLauncher()
        {
            var domain = AppDomain.CurrentDomain;
            var candidate = Assembly.ReflectionOnlyLoad(File.ReadAllBytes((string)domain.GetData("path")));
            var type = candidate.GetType("BasaltLauncher.OfflineMode", false);
            var flag = type == null ? null : type.GetField("OfflineBundleBuilderEnabled",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            domain.SetData("valid", flag != null && flag.IsLiteral &&
                object.Equals(flag.GetRawConstantValue(), false) &&
                candidate.GetName().Version.Equals(Assembly.GetExecutingAssembly().GetName().Version));
        }

        private static void StageLauncherFiles(OfflineBundleBuildSpec spec, string staging,
            OfflineBundleManifest manifest)
        {
            string exeSrc = spec.LauncherExecutablePath;
            if (string.IsNullOrWhiteSpace(exeSrc))
                exeSrc = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
                    "Basalt控制台.exe");
            if (!File.Exists(exeSrc))
                throw new FileNotFoundException(UiLanguage.T(
                    "缺少同目录正式版 Basalt控制台.exe，请先同步构建两个版本。",
                    "Missing release Basalt控制台.exe. Build both editions first."), exeSrc);

            string exeName = "Basalt控制台.exe";
            string exeDst = Path.Combine(staging, "launcher", exeName);
            File.Copy(exeSrc, exeDst, true);
            // Inspect the staged bytes, never execute the candidate or trust its filename.
            if (!IsReleaseLauncher(exeDst))
                throw new InvalidDataException(UiLanguage.T(
                    "无法确认控制台为同版本正式版，已停止制作。请重新构建两个版本。",
                    "A matching release launcher is required. Rebuild both editions."));
            AddManifestFile(manifest, staging, "launcher/" + exeName, OfflineBundleFileRole.Launcher, true);

            string batContent = "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                "set \"BUNDLE_DIR=%~dp0..\"\r\n" +
                "start \"\" \"%~dp0Basalt控制台.exe\" --offline --import-bundle \"%BUNDLE_DIR%\"\r\n";
            string batDst = Path.Combine(staging, "launcher", "离线启动.bat");
            File.WriteAllText(batDst, batContent, new UTF8Encoding(false));
            AddManifestFile(manifest, staging, "launcher/离线启动.bat", OfflineBundleFileRole.LauncherScript, true);

            string guideDst = Path.Combine(staging, "launcher", "guide.html");
            WriteGuideHtml(guideDst);
            if (File.Exists(guideDst))
            {
                AddManifestFile(manifest, staging, "launcher/guide.html", OfflineBundleFileRole.Docs, false);
            }
        }

        private static void WriteGuideHtml(string destination)
        {
            try
            {
                using (Stream res = typeof(OfflineBundleBuilder).Assembly.GetManifestResourceStream("BasaltLauncher.guide.html"))
                {
                    if (res != null)
                    {
                        using (var outStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            res.CopyTo(outStream);
                        }
                        return;
                    }
                }
            }
            catch
            {
            }
            string localGuide = Path.Combine(LauncherStorage.LauncherDirectory, "assets", "guide.html");
            if (File.Exists(localGuide)) File.Copy(localGuide, destination, true);
        }

        private static void StageEngineFiles(OfflineBundleBuildSpec spec, string staging,
            OfflineBundleManifest manifest, Action<OfflineBundleBuildProgress> progress,
            CancellationToken cancel, out string engineZipPath)
        {
            if (EngineArchiveProviderForTests != null)
            {
                string srcZip = EngineArchiveProviderForTests(spec, cancel);
                if (string.IsNullOrWhiteSpace(srcZip) || !File.Exists(srcZip))
                    throw new FileNotFoundException("测试引擎包不存在。", srcZip);
                string fileName = Path.GetFileName(srcZip);
                engineZipPath = Path.Combine(staging, "engine", fileName);
                File.Copy(srcZip, engineZipPath, true);
                manifest.EngineAssetName = fileName;
                manifest.EngineTag = string.IsNullOrWhiteSpace(spec.EngineTag) ? "v0.0.0-test" : spec.EngineTag;
                manifest.EngineVersion = manifest.EngineTag.TrimStart('v', 'V');
                manifest.Provenance = OfflineBundleManifest.ProvenanceKey(OfflineBundleProvenance.CustomUnverified);
                manifest.ProvenanceDetail = "Self-made test bundle (integrity only)";
                AddManifestFile(manifest, staging, "engine/" + fileName, OfflineBundleFileRole.EngineZip, true);
                return;
            }

            if (spec.EngineChannel == EngineChannelKind.OfficialBlackwell)
            {
                string tag = string.IsNullOrWhiteSpace(spec.EngineTag)
                    ? BasaltUpdateChecker.FetchLatestRelease(cancel).Tag
                    : BasaltUpdateChecker.NormalizeVersionText(spec.EngineTag);
                BasaltUpdateChecker.SignedReleaseBundle signed =
                    BasaltUpdateChecker.FetchSignedReleaseBundle(tag, spec.TargetArchitecture, cancel);
                BasaltReleaseAsset asset = signed.Asset;
                engineZipPath = Path.Combine(staging, "engine", asset.FileName);
                BasaltUpdater.DownloadFile(asset.Url, engineZipPath,
                    delegate(int pct, long rec, long tot)
                    {
                        int mapped = 18 + (pct >= 0 ? pct * 15 / 100 : 5);
                        Report(progress, 2, mapped,
                            UiLanguage.T("正在下载官方引擎 " + tag + "…", "Downloading official engine " + tag + "…"),
                            SetupFormat.Bytes(rec) + (tot > 0 ? " / " + SetupFormat.Bytes(tot) : ""));
                    }, cancel);
                if (asset.Size > 0 && new FileInfo(engineZipPath).Length != asset.Size)
                    throw new InvalidDataException("官方引擎包大小与签名清单不一致。");
                if (!string.Equals(OfflinePathGuard.ComputeSha256(engineZipPath), asset.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("官方引擎包 SHA-256 与签名清单不一致。");

                string relJson = Path.Combine(staging, "engine", "release.json");
                string relSig = Path.Combine(staging, "engine", "release.json.minisig");
                File.WriteAllBytes(relJson, signed.ManifestBytes);
                File.WriteAllText(relSig, signed.SignatureText, new UTF8Encoding(false));

                manifest.EngineTag = tag;
                manifest.EngineVersion = tag.TrimStart('v', 'V');
                manifest.EngineAssetName = asset.FileName;
                manifest.Provenance = OfflineBundleManifest.ProvenanceKey(OfflineBundleProvenance.OfficialSigned);
                manifest.ProvenanceDetail = "Official Basalt signed release.json + MiniSign";
                AddManifestFile(manifest, staging, "engine/" + asset.FileName, OfflineBundleFileRole.EngineZip, true);
                AddManifestFile(manifest, staging, "engine/release.json", OfflineBundleFileRole.OfficialManifest, true);
                AddManifestFile(manifest, staging, "engine/release.json.minisig", OfflineBundleFileRole.OfficialSignature, true);
                return;
            }

            // Community release (Windows x64 only)
            CommunityEngineRelease release = CommunityEngineCatalog.Find(spec.EngineChannel);
            if (!string.IsNullOrWhiteSpace(spec.EngineTag))
            {
                if (release == null || !string.Equals(release.Tag, spec.EngineTag.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    CommunityEngineRelease latest = CommunityUpdates.Latest(spec.EngineChannel, cancel);
                    if (!string.Equals(latest.Tag, spec.EngineTag.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(UiLanguage.T(
                            "目标版本与所选渠道不匹配，请重新获取最新版本或留空。",
                            "Version unavailable for this channel. Fetch latest or leave the version blank."));
                    release = latest;
                }
            }
            else
            {
                try { release = CommunityUpdates.Latest(spec.EngineChannel, cancel); }
                catch { }
            }
            if (release == null)
                throw new InvalidOperationException("找不到该社区渠道的可用正式版。");

            engineZipPath = Path.Combine(staging, "engine", release.AssetName);
            BasaltUpdater.DownloadFile(release.DownloadUrl, engineZipPath,
                delegate(int pct, long rec, long tot)
                {
                    int mapped = 18 + (pct >= 0 ? pct * 15 / 100 : 5);
                    Report(progress, 2, mapped,
                        UiLanguage.T("正在下载社区引擎 " + release.Tag + "…", "Downloading community engine " + release.Tag + "…"),
                        SetupFormat.Bytes(rec) + (tot > 0 ? " / " + SetupFormat.Bytes(tot) : ""));
                }, cancel);
            if (release.Size > 0 && new FileInfo(engineZipPath).Length != release.Size)
                throw new InvalidDataException("社区引擎包大小不一致。");
            if (!string.Equals(OfflinePathGuard.ComputeSha256(engineZipPath), release.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("社区引擎包 SHA-256 校验失败。");

            manifest.EngineTag = release.Tag;
            manifest.EngineVersion = CommunityUpdates.VersionOf(release.Channel, release.Tag).ToString(3);
            manifest.EngineAssetName = release.AssetName;
            manifest.Provenance = OfflineBundleManifest.ProvenanceKey(OfflineBundleProvenance.CommunityDigest);
            manifest.ProvenanceDetail = release.RepositoryUrl + " (" + release.Tag + ")";
            AddManifestFile(manifest, staging, "engine/" + release.AssetName, OfflineBundleFileRole.EngineZip, true);
        }

        private static string ExtractDependencyManifest(string engineZipPath, string tempDir)
        {
            string foundPyproject = null;
            string foundRequirements = null;
            string foundWinRequirements = null;
            string foundLock = null;
            using (ZipArchive archive = ZipFile.OpenRead(engineZipPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrEmpty(name)) continue;
                    string dest = null;
                    if (string.Equals(name, "pyproject.toml", StringComparison.OrdinalIgnoreCase) && foundPyproject == null)
                    {
                        dest = Path.Combine(tempDir, "pyproject.toml");
                        foundPyproject = dest;
                    }
                    else if (string.Equals(name, "requirements.txt", StringComparison.OrdinalIgnoreCase) && foundRequirements == null)
                    {
                        dest = Path.Combine(tempDir, "requirements.txt");
                        foundRequirements = dest;
                    }
                    else if (string.Equals(name, "requirements-windows.txt", StringComparison.OrdinalIgnoreCase) && foundWinRequirements == null)
                    {
                        dest = Path.Combine(tempDir, "requirements-windows.txt");
                        foundWinRequirements = dest;
                    }
                    else if (string.Equals(name, "uv.lock", StringComparison.OrdinalIgnoreCase) && foundLock == null)
                    {
                        dest = Path.Combine(tempDir, "uv.lock");
                        foundLock = dest;
                    }
                    if (dest != null)
                    {
                        entry.ExtractToFile(dest, true);
                    }
                }
            }
            string selected = foundPyproject ?? foundRequirements ?? foundWinRequirements;
            if (string.IsNullOrWhiteSpace(selected))
            {
                throw new InvalidDataException("引擎压缩包内缺少 pyproject.toml、requirements.txt 或 requirements-windows.txt。");
            }
            if (selected == foundWinRequirements)
            {
                string rawText = File.ReadAllText(selected, Encoding.UTF8);
                if (rawText.IndexOf("--hash=", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var clean = new List<string>();
                    foreach (string raw in rawText.Split('\n'))
                    {
                        string line = (raw ?? "").Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        int hashIdx = line.IndexOf("--hash=", StringComparison.OrdinalIgnoreCase);
                        if (hashIdx >= 0) line = line.Substring(0, hashIdx).Trim();
                        line = line.TrimEnd('\\').Trim();
                        if (line.Length > 0 && !line.StartsWith("--", StringComparison.Ordinal))
                            clean.Add(line);
                    }
                    if (clean.Count > 0)
                    {
                        string cleanPath = Path.Combine(tempDir, "requirements-clean.txt");
                        File.WriteAllLines(cleanPath, clean.ToArray(), new UTF8Encoding(false));
                        selected = cleanPath;
                    }
                }
            }
            return selected;
        }

        private static void StageRuntimeFiles(OfflineBundleBuildSpec spec, string hostUvExe,
            string staging, OfflineBundleManifest manifest,
            Action<OfflineBundleBuildProgress> progress, CancellationToken cancel)
        {
            string runtimeDir = Path.Combine(staging, "runtime");
            if (RuntimeFilesProviderForTests != null)
            {
                string[] files = RuntimeFilesProviderForTests(spec, cancel);
                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        string src = files[i];
                        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
                        string name = Path.GetFileName(src);
                        string dst = Path.Combine(runtimeDir, name);
                        File.Copy(src, dst, true);
                        string role = name.EndsWith(".whl", StringComparison.OrdinalIgnoreCase)
                            ? OfflineBundleFileRole.RuntimeUvWheel
                            : (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                                ? OfflineBundleFileRole.RuntimePythonArchive
                                : OfflineBundleFileRole.RuntimeVcRedist);
                        AddManifestFile(manifest, staging, "runtime/" + name, role, true);
                    }
                }
                return;
            }

            // 1. Target architecture uv wheel
            string uvFile = RuntimeEnvironment.UvFileNameFor(spec.TargetArchitecture);
            string uvDest = Path.Combine(runtimeDir, uvFile);
            FileDownloader.Download(
                DownloadMirrors.UvWheel(
                    RuntimeEnvironment.UvWheelRelativeFor(spec.TargetArchitecture),
                    RuntimeEnvironment.UvWheelUrlFor(spec.TargetArchitecture)),
                uvDest, RuntimeEnvironment.UvWheelHashFor(spec.TargetArchitecture), -1, cancel, null);
            AddManifestFile(manifest, staging, "runtime/" + uvFile, OfflineBundleFileRole.RuntimeUvWheel, true);

            // 2. Target architecture Python 3.13 standalone archive
            string pyUrl, pyFileName, pyVersion, pySha256;
            ResolvePythonStandaloneUrl(hostUvExe, spec.TargetArchitecture, cancel,
                out pyUrl, out pyFileName, out pyVersion, out pySha256);
            manifest.PythonVersion = pyVersion;
            var pyEndpoints = new List<DownloadEndpoint>();
            string mirrorUrl = ConvertPythonStandaloneToMirror(pyUrl);
            if (!DownloadMirrors.PreferOfficial &&
                !string.IsNullOrWhiteSpace(mirrorUrl) &&
                !string.IsNullOrWhiteSpace(pySha256))
            {
                pyEndpoints.Add(new DownloadEndpoint("npmmirror Python 镜像", mirrorUrl, true));
            }
            pyEndpoints.Add(new DownloadEndpoint("astral.sh GitHub", pyUrl, false));
            string pyDest = Path.Combine(runtimeDir, pyFileName);
            Report(progress, 4, 52, UiLanguage.T("正在下载目标 Python " + pyVersion + "…", "Downloading Python " + pyVersion + "…"), pyFileName);
            FileDownloader.Download(pyEndpoints, pyDest,
                string.IsNullOrWhiteSpace(pySha256) ? null : pySha256, -1, cancel, null);
            AddManifestFile(manifest, staging, "runtime/" + pyFileName, OfflineBundleFileRole.RuntimePythonArchive, true);

            // 3. Target architecture VC++ redistributable (verified Microsoft Authenticode signature)
            string vcName = spec.TargetArchitecture == WindowsArchitectureKind.Arm64
                ? "vc_redist.arm64.exe" : "vc_redist.x64.exe";
            string vcDest = Path.Combine(runtimeDir, vcName);
            Report(progress, 4, 58, UiLanguage.T("正在下载目标 VC++ 运行库…", "Downloading VC++ runtime…"), vcName);
            FileDownloader.Download(
                DownloadMirrors.VcRedist(spec.TargetArchitecture),
                vcDest, null, -1, cancel, null,
                delegate(string path)
                {
                    return RuntimeEnvironment.IsPlausibleVcRedist(path) &&
                        RuntimeEnvironment.VerifyMicrosoftInstaller(path);
                });
            AddManifestFile(manifest, staging, "runtime/" + vcName, OfflineBundleFileRole.RuntimeVcRedist, true);
        }

        private static string NormalizeSha256Hex(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(7).Trim();
            }
            if (trimmed.Length != 64) return "";
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool hex = (c >= '0' && c <= '9') ||
                    (c >= 'a' && c <= 'f') ||
                    (c >= 'A' && c <= 'F');
                if (!hex) return "";
            }
            return trimmed.ToLowerInvariant();
        }

        private static void ResolvePythonStandaloneUrl(string hostUvExe, WindowsArchitectureKind arch,
            CancellationToken cancel, out string url, out string fileName, out string version, out string sha256)
        {
            url = "";
            fileName = "";
            version = "3.13";
            sha256 = "";
            RuntimeEnvironment.CommandResult res = RuntimeEnvironment.RunCommand(
                hostUvExe, "python list 3.13 --only-downloads --all-arches --output-format json",
                Environment.CurrentDirectory, null, 60000, null, cancel);
            if (res.TimedOut || res.ExitCode != 0)
            {
                throw new InvalidOperationException("无法通过 uv 获取 Python 3.13 下载地址：" + RuntimeEnvironment.Tail(res.AllText, 400));
            }
            string wantedArch = arch == WindowsArchitectureKind.Arm64 ? "aarch64" : "x86_64";
            var serializer = new JavaScriptSerializer();
            var items = serializer.DeserializeObject(res.Output.ToString()) as object[];
            if (items != null)
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var map = items[i] as Dictionary<string, object>;
                    if (map == null) continue;
                    string os = map.ContainsKey("os") ? Convert.ToString(map["os"]) : "";
                    string cpu = map.ContainsKey("arch") ? Convert.ToString(map["arch"]) : "";
                    string variant = map.ContainsKey("variant") ? Convert.ToString(map["variant"]) : "";
                    if (!string.Equals(os, "windows", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(cpu, wantedArch, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(variant, "default", StringComparison.OrdinalIgnoreCase)) continue;
                    url = map.ContainsKey("url") ? Convert.ToString(map["url"]) : "";
                    version = map.ContainsKey("version") ? Convert.ToString(map["version"]) : "3.13";
                    string rawSha = map.ContainsKey("sha256") ? Convert.ToString(map["sha256"]) : "";
                    sha256 = NormalizeSha256Hex(rawSha);
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        Uri uri = new Uri(url);
                        fileName = Uri.UnescapeDataString(uri.Segments[uri.Segments.Length - 1]);
                        return;
                    }
                }
            }
            throw new InvalidOperationException("uv 未返回适用于 " + WindowsArchitecture.Label(arch) + " 的 Python 3.13 安装包地址。");
        }

        private static string ConvertPythonStandaloneToMirror(string officialUrl)
        {
            const string prefix = "https://github.com/astral-sh/python-build-standalone/releases/download/";
            if (!string.IsNullOrWhiteSpace(officialUrl) &&
                officialUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return DownloadMirrors.PythonStandaloneMirror + officialUrl.Substring(prefix.Length);
            }
            return "";
        }

        private static void StageWheels(OfflineBundleBuildSpec spec, string hostUvExe,
            string requirementsFile, string staging, OfflineBundleManifest manifest,
            Action<OfflineBundleBuildProgress> progress, CancellationToken cancel)
        {
            string wheelsDir = Path.Combine(staging, "wheels");
            if (WheelsProviderForTests != null)
            {
                List<string> mockWheels = WheelsProviderForTests(spec, requirementsFile, cancel);
                if (mockWheels != null)
                {
                    for (int i = 0; i < mockWheels.Count; i++)
                    {
                        string src = mockWheels[i];
                        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
                        string name = Path.GetFileName(src);
                        File.Copy(src, Path.Combine(wheelsDir, name), true);
                        string role = name.EndsWith(".toml", StringComparison.OrdinalIgnoreCase)
                            ? OfflineBundleFileRole.WheelLock : OfflineBundleFileRole.Wheel;
                        AddManifestFile(manifest, staging, "wheels/" + name, role, true);
                    }
                }
                return;
            }

            string platform = PythonPlatformFor(spec.TargetArchitecture);
            string pylockPath = Path.Combine(wheelsDir, "pylock.toml");
            CompileWithMirrors(hostUvExe, requirementsFile, pylockPath, platform,
                DownloadMirrors.PypiIndexes(), cancel);

            List<OfflinePylockWheel> wheels;
            string parseErr;
            if (!OfflinePylockParser.TryParse(File.ReadAllText(pylockPath, Encoding.UTF8), out wheels, out parseErr))
            {
                throw new InvalidDataException("依赖解析未通过纯 wheel 校验：" + parseErr);
            }
            AddManifestFile(manifest, staging, "wheels/pylock.toml", OfflineBundleFileRole.WheelLock, true);

            for (int i = 0; i < wheels.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                OfflinePylockWheel w = wheels[i];
                string safeName = Path.GetFileName(w.FileName);
                string dst = Path.Combine(wheelsDir, safeName);
                int pct = 64 + (i * 12 / Math.Max(1, wheels.Count));
                Report(progress, 5, pct,
                    UiLanguage.T("正在下载依赖 wheel (" + (i + 1) + "/" + wheels.Count + ")…",
                        "Downloading wheel (" + (i + 1) + "/" + wheels.Count + ")…"),
                    safeName);
                var endpoints = BuildWheelEndpoints(w.Url, "PyPI wheel");
                FileDownloader.Download(endpoints, dst,
                    string.IsNullOrWhiteSpace(w.Sha256) ? null : w.Sha256,
                    w.Size > 0 ? w.Size : -1, cancel, null);
                AddManifestFile(manifest, staging, "wheels/" + safeName, OfflineBundleFileRole.Wheel, true);
            }

            // CUDA runtime wheels
            if (spec.TargetArchitecture == WindowsArchitectureKind.Arm64)
            {
                DownloadFixedArm64CudaWheel(staging, wheelsDir, manifest,
                    "nvidia_cuda_runtime-13.5.76-py3-none-win_arm64.whl",
                    RuntimeEnvironment.Arm64CudaRuntimeWheelRelative,
                    RuntimeEnvironment.Arm64CudaRuntimeWheelUrl,
                    RuntimeEnvironment.Arm64CudaRuntimeWheelHash,
                    RuntimeEnvironment.Arm64CudaRuntimeWheelSize, cancel);
                DownloadFixedArm64CudaWheel(staging, wheelsDir, manifest,
                    "nvidia_cublas-13.7.0.27-py3-none-win_arm64.whl",
                    RuntimeEnvironment.Arm64CublasWheelRelative,
                    RuntimeEnvironment.Arm64CublasWheelUrl,
                    RuntimeEnvironment.Arm64CublasWheelHash,
                    RuntimeEnvironment.Arm64CublasWheelSize, cancel);
                DownloadFixedArm64CudaWheel(staging, wheelsDir, manifest,
                    "nvidia_cuda_nvrtc-13.5.79-py3-none-win_arm64.whl",
                    RuntimeEnvironment.Arm64NvrtcWheelRelative,
                    RuntimeEnvironment.Arm64NvrtcWheelUrl,
                    RuntimeEnvironment.Arm64NvrtcWheelHash,
                    RuntimeEnvironment.Arm64NvrtcWheelSize, cancel);
            }
            else
            {
                string cudaIn = Path.Combine(Path.GetTempPath(), "basalt-cuda-in-" + Guid.NewGuid().ToString("N") + ".txt");
                string cudaLock = Path.Combine(wheelsDir, "pylock.cuda.toml");
                try
                {
                    File.WriteAllText(cudaIn,
                        "nvidia-cuda-runtime==" + RuntimeEnvironment.CudaRuntimeVersion + Environment.NewLine +
                        "nvidia-cublas==" + RuntimeEnvironment.CublasVersion + Environment.NewLine,
                        new UTF8Encoding(false));
                    CompileWithMirrors(hostUvExe, cudaIn, cudaLock, platform,
                        DownloadMirrors.CudaPypiIndexes(), cancel);
                    List<OfflinePylockWheel> cudaWheels;
                    string cudaErr;
                    if (!OfflinePylockParser.TryParse(File.ReadAllText(cudaLock, Encoding.UTF8), out cudaWheels, out cudaErr))
                    {
                        throw new InvalidDataException("CUDA 依赖解析未通过纯 wheel 校验：" + cudaErr);
                    }
                    AddManifestFile(manifest, staging, "wheels/pylock.cuda.toml", OfflineBundleFileRole.WheelLock, true);
                    for (int i = 0; i < cudaWheels.Count; i++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        OfflinePylockWheel cw = cudaWheels[i];
                        string safeName = Path.GetFileName(cw.FileName);
                        string dst = Path.Combine(wheelsDir, safeName);
                        Report(progress, 5, Math.Min(81, 78 + (i * 2)),
                            UiLanguage.T("正在下载 CUDA wheel…", "Downloading CUDA wheel…"), safeName);
                        FileDownloader.Download(
                            BuildWheelEndpoints(cw.Url, "CUDA PyPI wheel"),
                            dst, string.IsNullOrWhiteSpace(cw.Sha256) ? null : cw.Sha256,
                            cw.Size > 0 ? cw.Size : -1, cancel, null);
                        AddManifestFile(manifest, staging, "wheels/" + safeName, OfflineBundleFileRole.Wheel, true);
                    }
                }
                finally
                {
                    try { if (File.Exists(cudaIn)) File.Delete(cudaIn); } catch { }
                }
            }
        }

        private static void DownloadFixedArm64CudaWheel(string staging, string wheelsDir,
            OfflineBundleManifest manifest, string fileName, string relative, string url,
            string sha256, long size, CancellationToken cancel)
        {
            string dst = Path.Combine(wheelsDir, fileName);
            FileDownloader.Download(DownloadMirrors.UvWheel(relative, url), dst, sha256, size, cancel, null);
            AddManifestFile(manifest, staging, "wheels/" + fileName, OfflineBundleFileRole.Wheel, true);
        }

        private static List<DownloadEndpoint> BuildWheelEndpoints(string url, string primaryLabel)
        {
            var list = new List<DownloadEndpoint>();
            bool isOfficial = !string.IsNullOrWhiteSpace(url) &&
                url.IndexOf("files.pythonhosted.org", StringComparison.OrdinalIgnoreCase) >= 0;
            list.Add(new DownloadEndpoint(primaryLabel, url, !isOfficial));
            if (!isOfficial && !string.IsNullOrWhiteSpace(url))
            {
                int pkgIdx = url.IndexOf("/packages/", StringComparison.OrdinalIgnoreCase);
                if (pkgIdx >= 0)
                {
                    string fallbackUrl = "https://files.pythonhosted.org" + url.Substring(pkgIdx);
                    list.Add(new DownloadEndpoint("PyPI 源", fallbackUrl, false));
                }
            }
            return list;
        }

        private static void CompileWithMirrors(string uvExe, string inputFile, string outputPylock,
            string pythonPlatform, IList<DownloadEndpoint> indexes, CancellationToken cancel)
        {
            string lastErr = "";
            for (int i = 0; i < indexes.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string args = "pip compile --no-config --no-header --format pylock.toml" +
                    " --python-platform " + pythonPlatform +
                    " --python-version 3.13 --no-build" +
                    " --index-url " + RuntimeEnvironment.Quote(indexes[i].Url) +
                    " " + RuntimeEnvironment.Quote(inputFile) +
                    " -o " + RuntimeEnvironment.Quote(outputPylock);
                RuntimeEnvironment.CommandResult res = RuntimeEnvironment.RunCommand(
                    uvExe, args, Path.GetDirectoryName(outputPylock), null, 10 * 60 * 1000, null, cancel);
                if (!res.TimedOut && res.ExitCode == 0 && File.Exists(outputPylock))
                {
                    string lockText = File.ReadAllText(outputPylock, Encoding.UTF8);
                    if (lockText.IndexOf("file:", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        lockText.IndexOf("uv pip compile ", StringComparison.OrdinalIgnoreCase) >= 0)
                        throw new InvalidDataException(UiLanguage.T(
                            "依赖锁文件含本机来源或命令路径，请检查 uv 配置。",
                            "Dependency lock contains local sources or command paths. Check uv configuration."));
                    return;
                }
                lastErr = indexes[i].Name + ": " + RuntimeEnvironment.Tail(res.AllText, 600);
            }
            throw new InvalidOperationException("无法解析目标平台 Python wheel 依赖：" + lastErr);
        }

        private static void StageModels(OfflineBundleBuildSpec spec, string staging,
            OfflineBundleManifest manifest, CancellationToken cancel)
        {
            string modelsDir = Path.Combine(staging, "models");
            Directory.CreateDirectory(modelsDir);
            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < spec.SelectedModelPaths.Count; i++)
            {
                string primary = spec.SelectedModelPaths[i];
                if (string.IsNullOrWhiteSpace(primary) || !File.Exists(primary)) continue;
                if (!BasaltModelValidator.IsUsable(primary))
                {
                    throw new InvalidDataException("所选模型未通过 BASALTMF 文件头校验：" + Path.GetFileName(primary));
                }
                List<string> parts = ExpandModelParts(primary);
                for (int j = 0; j < parts.Count; j++)
                {
                    cancel.ThrowIfCancellationRequested();
                    string src = parts[j];
                    string name = Path.GetFileName(src);
                    if (!copied.Add(name)) continue;
                    string dst = Path.Combine(modelsDir, name);
                    File.Copy(src, dst, false);
                    AddManifestFile(manifest, staging, "models/" + name, OfflineBundleFileRole.Model, false);
                }
            }
        }

        private static void AddManifestFile(OfflineBundleManifest manifest, string stagingRoot,
            string relativePath, string role, bool required)
        {
            string full = OfflinePathGuard.SafeCombine(stagingRoot, relativePath);
            var info = new FileInfo(full);
            string sha = OfflinePathGuard.ComputeSha256(full);
            manifest.Files.Add(new OfflineBundleFileEntry
            {
                Path = relativePath.Replace('\\', '/'),
                Role = role,
                Size = info.Length,
                Sha256 = sha,
                Required = required
            });
        }

        private static string BuildInstructions(OfflineBundleManifest manifest)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Basalt 控制台 · 纯离线部署包 / Offline Deployment Bundle");
            sb.AppendLine("==========================================================");
            sb.AppendLine("目标架构 / Target Architecture : " + manifest.TargetArchitecture);
            sb.AppendLine("目标显卡 / Target GPU          : " + manifest.TargetGpuSummary);
            sb.AppendLine("引擎渠道 / Engine Channel      : " + manifest.EngineChannel + " (" + manifest.EngineTag + ")");
            sb.AppendLine("来源验证 / Provenance          : " + OfflineBundleManifest.ProvenanceLabel(manifest.ParseProvenance()));
            sb.AppendLine("驱动前提 / Driver Requirement  : " + manifest.DriverRequirement);
            sb.AppendLine("包含模型 / Includes Models     : " + (manifest.IncludesModels ? "Yes" : "No"));
            sb.AppendLine("制作时间 / Created (UTC)       : " + manifest.CreatedUtc);
            sb.AppendLine();
            sb.AppendLine("【在无互联网的目标电脑上使用】");
            sb.AppendLine("1. 将整个 Basalt-Offline 文件夹复制到目标电脑（建议使用 NTFS 或 exFAT 磁盘）。");
            sb.AppendLine("2. 双击运行 launcher\\离线启动.bat（自动启用离线模式并引导导入当前部署包）。");
            sb.AppendLine("   也可在已安装的 Basalt 控制台 -> 配置向导 -> 点击「导入离线部署包」并选择本目录。");
            sb.AppendLine("3. 完成预检（架构、驱动、VC++、磁盘空间、完整性与来源校验）后选择目标运行目录，点击「开始导入」。");
            sb.AppendLine("4. 导入完成后自动完成深度自检并保持离线模式；本机推理、监控及已启用的局域网共享均可正常使用。");
            sb.AppendLine();
            sb.AppendLine("【注意事项】");
            sb.AppendLine("- 本部署包不包含制作机的个人配置、偏好、API Key、运行历史或日志。");
            sb.AppendLine("- 社区/自制离线包仅提供清单完整性校验，不授予官方在线原地更新凭据。");
            return sb.ToString();
        }

        private static void CommitStagingDirectory(string staging, string finalDir)
        {
            if (!Directory.Exists(finalDir))
            {
                Directory.Move(staging, finalDir);
                return;
            }
            string backup = finalDir + ".bak-" + Guid.NewGuid().ToString("N");
            Directory.Move(finalDir, backup);
            try
            {
                Directory.Move(staging, finalDir);
                DeleteDirectoryQuiet(backup);
            }
            catch
            {
                if (!Directory.Exists(finalDir) && Directory.Exists(backup))
                {
                    try { Directory.Move(backup, finalDir); }
                    catch { }
                }
                throw;
            }
        }

        private static void Report(Action<OfflineBundleBuildProgress> progress, int step,
            int percent, string message, string detail)
        {
            if (progress == null) return;
            try
            {
                progress(new OfflineBundleBuildProgress
                {
                    Step = step,
                    Percent = Math.Max(0, Math.Min(100, percent)),
                    Message = message ?? "",
                    Detail = detail ?? ""
                });
            }
            catch
            {
            }
        }

        private static void DeleteDirectoryQuiet(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch
            {
            }
        }
    }
}
