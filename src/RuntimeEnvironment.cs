using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace BasaltLauncher
{
    internal sealed class RuntimeEnvironmentStatus
    {
        internal bool RootExists;
        internal bool HasEngine;
        internal bool HasServe;
        internal bool MissingModelReader;
        internal bool HasRequirements;
        internal bool HasPython;
        internal bool PythonManaged;
        internal bool PythonProbed;
        internal bool PythonCompatible;
        internal bool DependenciesReady;
        internal bool CudaReady;
        internal bool VcRuntimeReady;
        internal bool EngineReady;
        internal bool DriverChecked;
        internal DriverRequirementStatus DriverStatus = DriverRequirementStatus.Unverified;
        internal string DriverVersion = "";
        internal string PythonVersion = "";
        internal string Note = "";
    }

    internal sealed class CudaLoadResult
    {
        internal bool Ready;
        internal string Detail = "";
        internal readonly List<string> Files = new List<string>();
        internal bool ReusedToolkit;
    }

    internal static class RuntimeEnvironment
    {
        internal const string UvVersion = "0.9.18";
        internal const string CudaRuntimeVersion = "13.0.96";
        internal const string CublasVersion = "13.0.2.14";
        internal const string CudaRuntimeVersionArm64 = "13.5.76";
        internal const string CublasVersionArm64 = "13.7.0.27";
        internal const string CudaNvrtcVersionArm64 = "13.5.79";

        private const string UvFileName = "uv-0.9.18-py3-none-win_amd64.whl";
        private const string UvFileNameArm64 = "uv-0.9.18-py3-none-win_arm64.whl";
        private const string UvWheelUrl =
            "https://files.pythonhosted.org/packages/11/0b/50e13ebc1eedb36d88524b7740f78351be33213073e3faf81ac8925d0c6e/" +
            "uv-0.9.18-py3-none-win_amd64.whl";
        private const string UvWheelUrlArm64 =
            "https://files.pythonhosted.org/packages/8c/d4/0bf338d863a3d9e5545e268d77a8e6afdd75d26bffc939603042f2e739f9/" +
            "uv-0.9.18-py3-none-win_arm64.whl";
        private const string UvWheelRelative =
            "packages/11/0b/50e13ebc1eedb36d88524b7740f78351be33213073e3faf81ac8925d0c6e/" +
            "uv-0.9.18-py3-none-win_amd64.whl";
        private const string UvWheelRelativeArm64 =
            "packages/8c/d4/0bf338d863a3d9e5545e268d77a8e6afdd75d26bffc939603042f2e739f9/" +
            "uv-0.9.18-py3-none-win_arm64.whl";
        private const string UvWheelHash =
            "c82b0e2e36b33e2146fba5f0ae6906b9679b3b5fe6a712e5d624e45e441e58e9";
        private const string UvWheelHashArm64 =
            "4c4ce0ed080440bbda2377488575d426867f94f5922323af6d4728a1cd4d091d";
        private const string UvExeHashX64 =
            "c2a8945544a94b91f5e9e2aee1515719db6460197f7a6f02ac3d238464e94159";
        private const string UvExeHashArm64 =
            "b438f0135f19b8011e7c303c1a241ad3df66906eab60470f2ba40057d381db35";

        // ARM64 CUDA 13.4+ wheels verified on PyPI (win_arm64, CUDA 13.5 runtime).
        internal const string Arm64CudaRuntimeWheelUrl =
            "https://files.pythonhosted.org/packages/ad/19/9803a26ba75d3992391bdadf70621caf0162d2f1347da73618adff4db0c4/" +
            "nvidia_cuda_runtime-13.5.76-py3-none-win_arm64.whl";
        internal const string Arm64CudaRuntimeWheelRelative =
            "packages/ad/19/9803a26ba75d3992391bdadf70621caf0162d2f1347da73618adff4db0c4/" +
            "nvidia_cuda_runtime-13.5.76-py3-none-win_arm64.whl";
        internal const string Arm64CudaRuntimeWheelHash =
            "b6012ba478ec8dd01fdb0b5bf5259d5c05bb5be1c571fb27d090d810846e0d61";
        internal const long Arm64CudaRuntimeWheelSize = 2778768;
        internal const string Arm64CublasWheelUrl =
            "https://files.pythonhosted.org/packages/dc/23/cd11c07b44a9c1c9f1d4da889f6aac473e43d433995be9d47b973aa96f1c/" +
            "nvidia_cublas-13.7.0.27-py3-none-win_arm64.whl";
        internal const string Arm64CublasWheelRelative =
            "packages/dc/23/cd11c07b44a9c1c9f1d4da889f6aac473e43d433995be9d47b973aa96f1c/" +
            "nvidia_cublas-13.7.0.27-py3-none-win_arm64.whl";
        internal const string Arm64CublasWheelHash =
            "4cf58f2c8a4743a2717b0f5c51a90f0d93ada416d71eb3d96b17ca29b7af0106";
        internal const long Arm64CublasWheelSize = 154026995;
        internal const string Arm64NvrtcWheelUrl =
            "https://files.pythonhosted.org/packages/8c/ce/bf6974d1bcb0523fa82c9bbc52fd626b3ac8ba3be8d32366e120e515ee6c/" +
            "nvidia_cuda_nvrtc-13.5.79-py3-none-win_arm64.whl";
        internal const string Arm64NvrtcWheelRelative =
            "packages/8c/ce/bf6974d1bcb0523fa82c9bbc52fd626b3ac8ba3be8d32366e120e515ee6c/" +
            "nvidia_cuda_nvrtc-13.5.79-py3-none-win_arm64.whl";
        internal const string Arm64NvrtcWheelHash =
            "a26a83e9af8c924e815812345ef89797036f37f9831eeb2f631bc45da5489304";
        internal const long Arm64NvrtcWheelSize = 45116821;

        private const int VcRedistMinimumMinor = 44;

        internal static WindowsArchitectureKind TargetArchitecture
        {
            get { return WindowsArchitecture.CurrentOs; }
        }

        internal static bool IsArm64
        {
            get { return TargetArchitecture == WindowsArchitectureKind.Arm64; }
        }

        internal static string ActiveCudaRuntimeVersion
        {
            get { return IsArm64 ? CudaRuntimeVersionArm64 : CudaRuntimeVersion; }
        }

        internal static string ActiveCublasVersion
        {
            get { return IsArm64 ? CublasVersionArm64 : CublasVersion; }
        }

        internal static string UvFileNameFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? UvFileNameArm64 : UvFileName;
        }

        internal static string UvWheelUrlFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? UvWheelUrlArm64 : UvWheelUrl;
        }

        internal static string UvWheelRelativeFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? UvWheelRelativeArm64 : UvWheelRelative;
        }

        internal static string UvWheelHashFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? UvWheelHashArm64 : UvWheelHash;
        }

        internal static string UvExeHashFor(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? UvExeHashArm64 : UvExeHashX64;
        }

        internal static string UvCacheFolderName(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64
                ? "uv-" + UvVersion + "-arm64" : "uv-" + UvVersion;
        }

        internal static string PythonWheelTag(WindowsArchitectureKind architecture)
        {
            return architecture == WindowsArchitectureKind.Arm64 ? "win_arm64" : "win_amd64";
        }

        internal static string Hash(string path)
        {
            using (var input = File.OpenRead(path))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal static string HashText(string text)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(new UTF8Encoding(false).GetBytes(text)))
                    .Replace("-", "").ToLowerInvariant();
        }

        internal static string RuntimeRoot(string root)
        {
            return Path.Combine(root, ".basalt-runtime");
        }

        internal static string ManagedDirectory(string root, string requirements)
        {
            string prefix = ManagedPrefix(requirements);
            string selector = Path.Combine(root, Selector);
            if (File.Exists(selector))
            {
                string name = File.ReadAllText(selector).Trim();

                Guid id;
                if (name.StartsWith(prefix + "-", StringComparison.Ordinal) &&
                    Guid.TryParseExact(name.Substring(prefix.Length + 1), "N", out id))
                    return Path.Combine(RuntimeRoot(root), name);
            }
            return Path.Combine(RuntimeRoot(root), prefix);
        }

        /// <summary>
        /// Side-by-side environment identity. A manifest that shares its folder
        /// with uv.lock also hashes the lock file, so a lock-only upgrade (same
        /// pyproject.toml, different pinned versions) never reuses a stale venv.
        /// </summary>
        private static string ManagedPrefix(string requirements)
        {
            return ManagedPrefix(requirements, TargetArchitecture);
        }

        internal static string ManagedPrefix(string requirements, WindowsArchitectureKind architecture)
        {
            string identity = Hash(requirements);
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(requirements));
                string lockPath = string.IsNullOrWhiteSpace(directory) ? null :
                    Path.Combine(directory, "uv.lock");
                if (!string.IsNullOrWhiteSpace(lockPath) && File.Exists(lockPath))
                    identity = HashText(identity + "|" + Hash(lockPath));
            }
            catch (IOException)
            {
                // An unreadable lock file must not make the runtime folder vanish;
                // fall back to the manifest hash and let installation report errors.
            }
            catch (UnauthorizedAccessException)
            {
            }
            // Keep the historical x64 folder name byte-for-byte identical so an
            // existing x64 runtime is still selected after an in-place upgrade.
            if (architecture == WindowsArchitectureKind.Arm64)
            {
                identity = HashText(identity + "|arch=arm64");
            }
            return "v1-" + identity.Substring(0, 16);
        }

        internal const string Selector = ".basalt-python";

        internal static string Selection(string python)
        {
            return Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(python)));
        }

        internal static string RequirementsPath(string package)
        {
            string project = Path.Combine(package, "pyproject.toml");
            if (File.Exists(project)) return project;
            string req = Path.Combine(package, "requirements.txt");
            if (File.Exists(req)) return req;
            string winReq = Path.Combine(package, "requirements-windows.txt");
            return File.Exists(winReq) ? winReq : req;
        }

        private static string ManagedPython(string env)
        {
            return Path.Combine(env, "Scripts", "python.exe");
        }

        /// <summary>
        /// Fast lookup used by the service start path. A managed environment
        /// must have its venv marker, interpreter and ready marker; a
        /// half-installed folder never counts as ready.
        /// </summary>
        internal static string Python(string root)
        {
            try
            {
                string requirements = RequirementsPath(root);
                string selector = Path.Combine(root, Selector);
                string selected = File.Exists(selector) ? File.ReadAllText(selector).Trim() : "";
                if (selected == ".venv" || selected == "venv" || selected == "env")
                {
                    string local = LocalPython(root, selected);
                    if (local != null) return local;
                }
                if (File.Exists(requirements))
                {
                    string managed = ManagedDirectory(root, requirements);
                    string managedPython = ManagedPython(managed);
                    if (File.Exists(Path.Combine(managed, "ready")) &&
                        File.Exists(managedPython) &&
                        File.Exists(Path.Combine(managed, "pyvenv.cfg")))
                        return managedPython;
                }
            }
            catch
            {
                // An unreadable requirements file or a locked runtime folder
                // must not crash the UI; fall through to the visible .venv.
            }
            return LocalPython(root);
        }

        private static string LocalPython(string root, string selected = null)
        {
            foreach (string name in new[] { ".venv", "venv", "env" })
            {
                if (selected != null && name != selected) continue;
                string dir = Path.Combine(root, name);
                string python = ManagedPython(dir);
                if (File.Exists(python) && File.Exists(Path.Combine(dir, "pyvenv.cfg"))) return python;
            }
            return null;
        }

        internal static string EnsureModelsFolder(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            return LauncherStorage.ResolveModelsDirectory(root, LauncherStorage.ReadModelsDirectory(), true);
        }

        /// <summary>
        /// Adds the CUDA runtime and cuBLAS folders to a child process PATH.
        /// Both the Basalt-managed wheels and a system CUDA Toolkit are
        /// considered, because either can satisfy the engine.
        /// </summary>
        internal static void SetLibraryPath(ProcessStartInfo psi, string python)
        {
            if (psi == null) return;
            // A stale PYTHONHOME/PYTHONPATH from another tool would make the
            // bundled interpreter look at the wrong standard library.
            try
            {
                psi.EnvironmentVariables.Remove("PYTHONHOME");
                psi.EnvironmentVariables.Remove("PYTHONPATH");
            }
            catch
            {
            }
            var dirs = LibraryDirectories(python);
            if (dirs.Count == 0) return;
            string existing = "";
            try
            {
                existing = psi.EnvironmentVariables["PATH"] ?? "";
            }
            catch
            {
            }
            psi.EnvironmentVariables["PATH"] = string.Join(";", dirs.ToArray()) +
                (existing.Length == 0 ? "" : ";" + existing);
        }

        // -----------------------------------------------------------------
        // Inspect
        // -----------------------------------------------------------------
        internal static RuntimeEnvironmentStatus Inspect(string root, string package, bool deep)
        {
            var status = new RuntimeEnvironmentStatus();
            if (string.IsNullOrWhiteSpace(root)) return status;
            try
            {
                status.RootExists = Directory.Exists(root);
                status.VcRuntimeReady = VisualCppInstalled();
                status.HasEngine = File.Exists(RuntimeLayout.Engine(root));
                status.HasServe = RuntimeLayout.HasServer(root);
                status.HasRequirements = File.Exists(RequirementsPath(
                    string.IsNullOrWhiteSpace(package) ? root : package));
                string python = Python(root);
                status.HasPython = !string.IsNullOrWhiteSpace(python) && File.Exists(python);
                if (!status.HasPython) return status;
                status.PythonManaged = python.IndexOf(".basalt-runtime",
                    StringComparison.OrdinalIgnoreCase) >= 0;
                if (!deep) return status;
                string version;
                bool compatible;
                string detail;
                if (ProbeInterpreter(python, root, out version, out compatible, out detail))
                {
                    status.PythonProbed = true;
                    status.PythonCompatible = compatible;
                    status.PythonVersion = version;
                    if (!compatible)
                    {
                        status.Note = "现有 Python " + version + " 与 Basalt 需要的 3.12 或更高版本的 " +
                            WindowsArchitecture.Label(TargetArchitecture) + " 解释器不一致。";
                        return status;
                    }
                    string probe;
                    bool modules = ProbeModules(python, root, out probe);
                    status.DependenciesReady = modules;
                    CudaLoadResult cuda = modules ? CheckCuda(python, root) : null;
                    status.CudaReady = cuda != null && cuda.Ready;
                    if (!modules)
                    {
                        status.MissingModelReader = probe.Contains("No module named 'model_file'");
                        status.Note = (status.MissingModelReader ? "缺少 tools/model_file.py。" :
                            "Python 依赖缺失或版本不匹配。") + Tail(probe, 1200);
                    }
                    else if (!status.CudaReady)
                    {
                        status.Note = "CUDA 运行库不可用，请修复环境。";
                    }
                    else
                    {
                        EngineRuntimeCheck.Verify(root, python);
                        status.EngineReady = true;
                    }
                }
                else
                {
                    status.Note = string.IsNullOrWhiteSpace(detail)
                        ? "Python 环境缺少必要文件，需要修复。"
                        : detail;
                }
            }
            catch (Exception ex)
            {
                status.Note = ex.Message;
            }
            return status;
        }

        // -----------------------------------------------------------------
        // Prepare
        // -----------------------------------------------------------------
        internal static string Prepare(string root, string package, Action<SetupProgressUpdate> progress)
        {
            return Prepare(root, package, progress, CancellationToken.None);
        }

        internal static string Prepare(string root, string package, Action<SetupProgressUpdate> progress,
            CancellationToken cancel)
        {
            return PrepareForUpdate(root, package, progress, cancel, null);
        }

        internal static string PrepareOffline(string root, string uvWheelPath,
            string pythonArchivePath, string wheelsDirectory, WindowsArchitectureKind arch,
            Action<SetupProgressUpdate> progress, CancellationToken cancel,
            out string createdEnvDir)
        {
            createdEnvDir = null;
            cancel.ThrowIfCancellationRequested();
            string requirements = RequirementsPath(root);
            if (!File.Exists(requirements))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Check,
                    "运行目录缺少 pyproject.toml 或 requirements.txt，无法离线创建 Python 环境。", null,
                    requirements, null, 0, 0);
            }
            if (string.IsNullOrWhiteSpace(uvWheelPath) || !File.Exists(uvWheelPath))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Tool,
                    "离线包缺少 uv 安装工具 wheel。", null, uvWheelPath, null, 0, 0);
            }
            if (string.IsNullOrWhiteSpace(pythonArchivePath) || !File.Exists(pythonArchivePath))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Python,
                    "离线包缺少 Python 独立归档包。", null, pythonArchivePath, null, 0, 0);
            }
            if (string.IsNullOrWhiteSpace(wheelsDirectory) || !Directory.Exists(wheelsDirectory))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Dependencies,
                    "离线包缺少 wheels 依赖目录。", null, wheelsDirectory, null, 0, 0);
            }

            EnsureWritable(root);
            string home = RuntimeRoot(root);
            Directory.CreateDirectory(home);
            string cacheDir = Path.Combine(home, "cache");
            string toolsDir = Path.Combine(home, "tools", "uv-" + UvVersion + "-offline");
            string pythonExtractDir = Path.Combine(home, "python", "cpython-offline-" + Guid.NewGuid().ToString("N"));
            string envDir = Path.Combine(home, ManagedPrefix(requirements) + "-" + Guid.NewGuid().ToString("N"));
            createdEnvDir = envDir;

            var offlineEnvVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "UV_OFFLINE", "1" },
                { "UV_NO_INDEX", "1" },
                { "UV_PYTHON_DOWNLOADS", "never" },
                { "UV_NO_CONFIG", "1" },
                { "UV_CACHE_DIR", cacheDir },
                { "PIP_NO_INDEX", "1" },
                { "PIP_DISABLE_PIP_VERSION_CHECK", "1" },
                { "HF_HUB_OFFLINE", "1" },
                { "TRANSFORMERS_OFFLINE", "1" }
            };

            try
            {
                Step(progress, 3, "正在解压并校验离线安装工具（uv）", 0.2, null, "uv " + UvVersion);
                cancel.ThrowIfCancellationRequested();
                string uvExe = ExtractUvFromWheel(uvWheelPath, toolsDir, arch);
                Step(progress, 3, "离线安装工具已就绪", 1);

                Step(progress, 4, "正在解压离线 Python 归档包", 0.2, null, "Python 3.13");
                cancel.ThrowIfCancellationRequested();
                Directory.CreateDirectory(pythonExtractDir);
                OfflineTarGzExtractor.ExtractSafely(pythonArchivePath, pythonExtractDir,
                    OfflineTarGzExtractor.DefaultMaxTotalBytes, cancel);
                string bundledPython = FindBundledPythonExe(pythonExtractDir);
                if (string.IsNullOrWhiteSpace(bundledPython))
                {
                    throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Python,
                        "离线 Python 归档包内未找到 python.exe。", null, pythonExtractDir, null, 0, 0);
                }
                if (WindowsArchitecture.PeArchitecture(bundledPython) != arch)
                {
                    throw new SetupException(InstallFailureKind.CorruptEnvironment, SetupStage.Python,
                        "离线 Python 解释器架构与目标系统不匹配。", null, bundledPython, null, 0, 0);
                }

                Step(progress, 4, "正在最终路径创建离线 Python 环境", 0.7, null, "Python 3.13");
                Directory.CreateDirectory(Path.GetDirectoryName(envDir));
                CommandResult venvRes = RunCommand(uvExe,
                    "venv --no-config --offline --no-index --no-python-downloads --python " +
                    Quote(bundledPython) + " " + Quote(envDir),
                    root, offlineEnvVars, 5 * 60 * 1000, null, cancel);
                if (venvRes.TimedOut || venvRes.ExitCode != 0)
                {
                    throw new SetupException(InstallFailureKind.ProcessExit, SetupStage.Python,
                        "离线创建 Python 环境失败：" + Tail(venvRes.AllText, 800), null,
                        venvRes.AllText, null, 0, venvRes.ExitCode);
                }
                string python = ManagedPython(envDir);
                if (!File.Exists(python) || !File.Exists(Path.Combine(envDir, "pyvenv.cfg")))
                {
                    throw new SetupException(InstallFailureKind.CorruptEnvironment, SetupStage.Python,
                        "离线创建 venv 后缺少 python.exe 或 pyvenv.cfg。", null, venvRes.AllText, null, 0, 0);
                }

                Step(progress, 5, "正在离线安装 Python 依赖（禁用联网索引与源码构建）", 0.25, null, Path.GetFileName(requirements));
                cancel.ThrowIfCancellationRequested();
                CommandResult depsRes = RunCommand(uvExe,
                    "pip install --no-config --offline --no-index --no-build --no-python-downloads" +
                    " --find-links " + Quote(wheelsDirectory) +
                    " --python " + Quote(python) +
                    " -r " + Quote(requirements),
                    root, offlineEnvVars, 30 * 60 * 1000, null, cancel);
                if (depsRes.TimedOut || depsRes.ExitCode != 0)
                {
                    string missingInfo = DescribeOfflineMissingWheel(depsRes.AllText);
                    throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Dependencies,
                        "离线安装依赖失败" + (string.IsNullOrWhiteSpace(missingInfo) ? "" : "（" + missingInfo + "）") +
                        "：" + Tail(depsRes.AllText, 900),
                        null, depsRes.AllText, null, 0, depsRes.ExitCode);
                }
                Step(progress, 5, "离线 Python 依赖已安装", 1);

                Step(progress, 6, "正在离线安装 CUDA 运行库", 0.3, null, "cudart / cuBLAS");
                cancel.ThrowIfCancellationRequested();
                string cudaArgs;
                if (arch == WindowsArchitectureKind.Arm64)
                {
                    string rtWhl = Path.Combine(wheelsDirectory, "nvidia_cuda_runtime-13.5.76-py3-none-win_arm64.whl");
                    string blasWhl = Path.Combine(wheelsDirectory, "nvidia_cublas-13.7.0.27-py3-none-win_arm64.whl");
                    string nvrtcWhl = Path.Combine(wheelsDirectory, "nvidia_cuda_nvrtc-13.5.79-py3-none-win_arm64.whl");
                    if (!File.Exists(rtWhl) || !File.Exists(blasWhl) || !File.Exists(nvrtcWhl))
                    {
                        throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Cuda,
                            "离线包缺少 ARM64 CUDA 13.5 运行库 wheel。", null, wheelsDirectory, null, 0, 0);
                    }
                    cudaArgs = "pip install --no-config --offline --no-index --no-deps --no-build --no-python-downloads" +
                        " --python " + Quote(python) + " " + Quote(rtWhl) + " " + Quote(blasWhl) + " " + Quote(nvrtcWhl);
                }
                else
                {
                    cudaArgs = "pip install --no-config --offline --no-index --no-build --no-python-downloads" +
                        " --find-links " + Quote(wheelsDirectory) +
                        " --python " + Quote(python) +
                        " nvidia-cuda-runtime==" + CudaRuntimeVersion + " nvidia-cublas==" + CublasVersion;
                }
                CommandResult cudaRes = RunCommand(uvExe, cudaArgs, root, offlineEnvVars,
                    30 * 60 * 1000, null, cancel);
                if (cudaRes.TimedOut || cudaRes.ExitCode != 0)
                {
                    string missingInfo = DescribeOfflineMissingWheel(cudaRes.AllText);
                    throw new SetupException(InstallFailureKind.CudaLoad, SetupStage.Cuda,
                        "离线安装 CUDA 运行库失败" + (string.IsNullOrWhiteSpace(missingInfo) ? "" : "（" + missingInfo + "）") +
                        "：" + Tail(cudaRes.AllText, 900),
                        null, cudaRes.AllText, null, 0, cudaRes.ExitCode);
                }

                Step(progress, 7, "正在执行离线环境深度自检", 0.25, null, "Python / 模块 / CUDA / 引擎");
                cancel.ThrowIfCancellationRequested();
                string installedVersion, interpreterDetail;
                bool installedCompatible;
                if (!ProbeInterpreter(python, root, out installedVersion, out installedCompatible, out interpreterDetail) ||
                    !installedCompatible)
                {
                    throw new SetupException(InstallFailureKind.CorruptEnvironment, SetupStage.Verify,
                        "离线 Python 解释器自检失败：" + interpreterDetail, null, interpreterDetail, null, 0, 0);
                }
                string probeText;
                if (!ProbeModules(python, root, out probeText))
                {
                    throw new SetupException(InstallFailureKind.ImportValidation, SetupStage.Verify,
                        "离线依赖导入自检失败：" + Tail(probeText, 900), null, probeText, null, 0, 0);
                }
                CudaLoadResult cuda = CheckCuda(python, root);
                if (!cuda.Ready)
                {
                    throw new SetupException(InstallFailureKind.CudaLoad, SetupStage.Verify,
                        "离线 CUDA 运行库加载失败：" + cuda.Detail, null, cuda.Detail, null, 0, 0);
                }
                using (var check = new EngineRuntimeCheck(root))
                {
                    check.Validate(python, true);
                    WriteState(envDir, requirements, installedVersion, uvExe, cuda, "offline-bundle");
                    LauncherConfig.Write(Path.Combine(envDir, "ready"), "1");
                    check.Commit();
                }

                return python;
            }
            catch
            {
                DeleteDirectoryQuiet(envDir);
                DeleteDirectoryQuiet(pythonExtractDir);
                createdEnvDir = null;
                throw;
            }
        }

        private static string FindBundledPythonExe(string extractDir)
        {
            string direct = Path.Combine(extractDir, "python", "python.exe");
            if (File.Exists(direct)) return direct;
            string top = Path.Combine(extractDir, "python.exe");
            if (File.Exists(top)) return top;
            try
            {
                string[] found = Directory.GetFiles(extractDir, "python.exe", SearchOption.AllDirectories);
                if (found.Length > 0) return found[0];
            }
            catch
            {
            }
            return null;
        }

        internal static string DescribeOfflineMissingWheel(string uvOutput)
        {
            if (string.IsNullOrWhiteSpace(uvOutput)) return "";
            string[] lines = uvOutput.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string l = (lines[i] ?? "").Trim();
                if (l.IndexOf("was not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("no solution found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("not found in the package registry", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("there is no version of", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("no matching distribution", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return l.Length > 140 ? l.Substring(0, 140) : l;
                }
            }
            return "";
        }

        internal static string PrepareForUpdate(string root, string package, Action<SetupProgressUpdate> progress,
            CancellationToken cancel, BasaltPreparedUpdate update)
        {
            cancel.ThrowIfCancellationRequested();
            WindowsArchitectureKind architecture = TargetArchitecture;
            if (architecture != WindowsArchitectureKind.X64 && architecture != WindowsArchitectureKind.Arm64)
            {
                throw new SetupException(InstallFailureKind.Unsupported, SetupStage.Check,
                    "当前系统架构不受支持。仅支持 Windows x64 与 Windows ARM64。", null);
            }
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Check,
                    "没有选择安装目录。", null);
            }
            string requirements = RequirementsPath(string.IsNullOrWhiteSpace(package) ? root : package);
            if (!File.Exists(requirements))
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Check,
                    "运行目录缺少 pyproject.toml 或 requirements.txt，无法创建 Python 环境。请重新解压 Basalt ZIP。", null,
                    requirements, null, 0, 0);
            }

            EnsureWritable(root);
            string home = RuntimeRoot(root);
            bool createdHome = !Directory.Exists(home);
            Directory.CreateDirectory(home);
            FileStream installLock = null;
            try
            {
                installLock = new FileStream(Path.Combine(home, "install.lock"),
                    FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (Exception ex)
            {
                throw new SetupException(InstallFailureKind.InstallLocked, SetupStage.Check,
                    "另一个安装进程正在使用该目录。", ex, ex.ToString(), null, 0, 0);
            }
            if (createdHome && update != null) update.TrackRuntimeHome(root);
            try
            {
                return PrepareLocked(root, requirements, home, progress, cancel, update);
            }
            finally
            {
                try { installLock.Dispose(); } catch { }
            }
        }

        private static string PrepareLocked(string root, string requirements, string home,
            Action<SetupProgressUpdate> progress, CancellationToken cancel, BasaltPreparedUpdate update, bool forceManaged = false)
        {
            cancel.ThrowIfCancellationRequested();
            string env = ManagedDirectory(root, requirements);
            string probeRoot = Path.GetDirectoryName(requirements);
            if (string.IsNullOrWhiteSpace(probeRoot)) probeRoot = root;
            string operation = "安装 Basalt 环境";
            string operationId = DiagnosticsLog.BeginOperation(DiagnosticsArea.Environment, operation,
                "root=" + root + Environment.NewLine + "requirements=" + requirements);
            Step(progress, 1, "正在检查安装目录和已有 Python、CUDA 环境", 0.05);

            try
            {
                ReportEnvironmentNotes();

                bool staged = !string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(probeRoot).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
                string managedPython = ManagedPython(env);
                bool managedReusable = !forceManaged && (!staged || File.Exists(Path.Combine(env, "ready"))) &&
                    CanReuse(managedPython, probeRoot, root);
                string userVenv = LocalPython(root);
                bool venvReusable = !forceManaged && !managedReusable && CanReuse(userVenv, probeRoot, root);
                bool pythonReused = managedReusable || venvReusable;
                string python = managedReusable ? managedPython : (venvReusable ? userVenv : null);
                // Rebuild side by side. Moving a populated venv can invalidate absolute paths.
                if (!pythonReused && (staged || forceManaged || Directory.Exists(env)))
                    env = Path.Combine(home, ManagedPrefix(requirements) + "-" +
                        Guid.NewGuid().ToString("N"));
                if (staged && !pythonReused && update != null)
                {
                    update.TrackRuntime(root, env);
                }
                Step(progress, 1, "已检查 Python 依赖版本和 CUDA 运行库", 1,
                    pythonReused ? "将复用兼容环境" : "将创建独立环境，保留原环境");

                // ---- Step 2: VC++ -------------------------------------------
                Step(progress, 2, "正在检查 VC++ 运行库", 0.05);
                cancel.ThrowIfCancellationRequested();
                if (VisualCppInstalled())
                {
                    Step(progress, 2, "VC++ 运行库已就绪", 1, "VC++ 运行库已就绪");
                }
                else
                {
                    EnsureVisualCpp(root, progress, cancel);
                    Step(progress, 2, "VC++ 运行库已就绪", 1, "VC++ 运行库已安装");
                }

                // ---- Step 3: uv tool ----------------------------------------
                Step(progress, 3, "正在检查环境安装工具（uv）", 0.1);
                cancel.ThrowIfCancellationRequested();
                string uvExe = null;
                if (!pythonReused)
                {
                    bool uvCached;
                    uvExe = FindCachedUv(out uvCached);
                    if (!uvCached) uvExe = InstallUv(progress, operationId, cancel);
                }
                Step(progress, 3, pythonReused ? "已有环境无需安装工具" : "安装工具已就绪", 1);

                // ---- Step 4: Python -----------------------------------------
                if (pythonReused)
                {
                    Step(progress, 4, "已复用现有 Python 环境", 1);
                }
                else
                {
                    python = CreatePythonEnvironment(uvExe, env, home, root, progress, cancel, forceManaged);
                }

                string installedVersion;
                bool installedCompatible;
                string interpreterDetail;
                if (!ProbeInterpreter(python, root, out installedVersion, out installedCompatible,
                        out interpreterDetail) || !installedCompatible)
                {
                    throw new SetupException(InstallFailureKind.CorruptEnvironment,
                        SetupStage.Python,
                        "Python 解释器不可用：" + interpreterDetail, null, interpreterDetail, null, 0, 0);
                }

                // ---- Step 5: service dependencies --------------------------
                if (pythonReused)
                {
                    Step(progress, 5, "已复用现有 Python 依赖", 1, "Python 依赖已就绪");
                }
                else
                {
                    try
                    {
                        InstallRequirements(uvExe, python, root, requirements, progress, operationId, cancel,
                            staged && update != null);
                    }
                    catch (SetupException failure)
                    {
                        if (forceManaged || installedVersion.StartsWith("3.13.", StringComparison.Ordinal) ||
                            failure.Kind != InstallFailureKind.ProcessExit ||
                            IsTruthy(Environment.GetEnvironmentVariable("UV_OFFLINE")) ||
                            IsTruthy(Environment.GetEnvironmentVariable("UV_NO_INDEX")) ||
                            string.Equals(Environment.GetEnvironmentVariable("UV_PYTHON_DOWNLOADS"), "never",
                                StringComparison.OrdinalIgnoreCase)) throw;
                        DiagnosticsLog.Warn(DiagnosticsArea.Environment, operation, "服务依赖",
                            "系统 Python " + installedVersion + " 安装依赖失败，改用托管 Python 3.13", failure.Message);
                        DiagnosticsLog.EndOperation(operationId, false, operation);
                        DeleteDirectoryQuiet(env);
                        return PrepareLocked(root, requirements, home, progress, cancel, update, true);
                    }
                }

                // ---- Step 6: CUDA runtime + cuBLAS -------------------------
                CudaLoadResult cuda = CheckCuda(python, root);
                if (cuda.Ready)
                {
                    Step(progress, 6, "已复用 CUDA 运行库", 1,
                        cuda.ReusedToolkit ? "已复用本机 CUDA 运行库" : "已复用 CUDA 运行库");
                }
                else
                {
                    if (pythonReused)
                        throw new SetupException(InstallFailureKind.CudaLoad, SetupStage.Cuda,
                            "运行库状态已变化，请重试修复：" + cuda.Detail, null);
                    InstallCuda(uvExe, python, root, progress, operationId, cancel, staged && update != null);
                    cuda = CheckCuda(python, root);
                    if (!cuda.Ready)
                    {
                        throw new SetupException(InstallFailureKind.CudaLoad,
                            SetupStage.Cuda,
                            "CUDA 运行库安装后仍无法加载：" + cuda.Detail, null, cuda.Detail, null,
                            0, 0);
                    }
                    Step(progress, 6, "CUDA 运行库已就绪", 1, "CUDA 运行库已就绪");
                }

                // ---- Step 7: verification ----------------------------------
                Step(progress, 7, "正在验证 Python 解释器", 0.15, null, "Python " + installedVersion);
                cancel.ThrowIfCancellationRequested();
                Step(progress, 7, "正在验证 Python 解释器", 0.4, null, "Python " + installedVersion);
                string probeText;
                if (!ProbeModules(python, probeRoot, out probeText))
                {
                    throw new SetupException(InstallFailureKind.ImportValidation,
                        SetupStage.Verify,
                        "Python 导入验证失败：" + Tail(probeText, 900), null, probeText, null, 0, 0);
                }
                Step(progress, 7, "正在检查服务依赖", 0.7, null, "serve.server 可导入");
                Step(progress, 7, "正在检查 CUDA 库能否加载", 0.9, null, "cudart / cuBLAS");
                if (!cuda.Ready)
                {
                    throw new SetupException(InstallFailureKind.CudaLoad, SetupStage.Verify,
                        "CUDA 库无法加载：" + cuda.Detail, null, cuda.Detail, null, 0, 0);
                }

                Step(progress, 7, "正在验证引擎能否启动", 0.96, null, "basalt.exe --version");
                cancel.ThrowIfCancellationRequested();
                using (var check = new EngineRuntimeCheck(probeRoot))
                {
                    check.Validate(python, !staged);
                    cancel.ThrowIfCancellationRequested();
                    SaveEnvironment(root, env, python, requirements, installedVersion, uvExe, cuda,
                        pythonReused, venvReusable, staged, managedReusable, progress);
                    check.Commit();
                }

                Step(progress, 8, "Python、CUDA 和引擎已就绪", 1, "引擎启动验证通过");
                DiagnosticsLog.Info(DiagnosticsArea.Environment, operation, "完成",
                    "Python " + installedVersion + " · CUDA " +
                    (cuda.ReusedToolkit ? "本机运行库" : "Basalt 运行库") + " · python=" + python);
                DiagnosticsLog.EndOperation(operationId, true, operation);
                return python;
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Error(DiagnosticsArea.Environment, operation, "安装环境",
                    "环境配置失败", ex, null, null, null, operationId);
                DiagnosticsLog.EndOperation(operationId, false, operation);
                throw;
            }
        }

        private static void SaveEnvironment(string root, string env, string python, string requirements,
            string installedVersion, string uvExe, CudaLoadResult cuda, bool pythonReused, bool venvReusable,
            bool staged, bool managedReusable, Action<SetupProgressUpdate> progress)
        {
            Step(progress, 8, "正在保存环境状态", 0.5);
            if (!pythonReused)
                WriteState(env, requirements, installedVersion, uvExe, cuda, "downloaded");
            if (!venvReusable && (!staged || !managedReusable) && !File.Exists(Path.Combine(env, "ready")))
                LauncherConfig.Write(Path.Combine(env, "ready"), "1");
            if (!staged)
            {
                LauncherConfig.Write(Path.Combine(root, Selector), Selection(python));
                if (venvReusable) WriteAdoptedState(root, python, installedVersion, cuda);
                EnsureModelsFolder(root);
            }
        }

        private static void ReportEnvironmentNotes()
        {
            string home = Environment.GetEnvironmentVariable("PYTHONHOME");
            string path = Environment.GetEnvironmentVariable("PYTHONPATH");
            if (!string.IsNullOrWhiteSpace(home) || !string.IsNullOrWhiteSpace(path))
            {
                DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境", "环境隔离",
                    "检测到 PYTHONHOME/PYTHONPATH，已在子进程中隔离：" +
                    (string.IsNullOrWhiteSpace(home) ? "" : "PYTHONHOME=" + home + " ") +
                    (string.IsNullOrWhiteSpace(path) ? "" : "PYTHONPATH=" + path));
            }
            string offline = Environment.GetEnvironmentVariable("UV_OFFLINE");
            string downloads = Environment.GetEnvironmentVariable("UV_PYTHON_DOWNLOADS");
            if (!string.IsNullOrWhiteSpace(offline) || !string.IsNullOrWhiteSpace(downloads))
            {
                DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境", "下载策略",
                    "UV_OFFLINE=" + (offline ?? "") + " UV_PYTHON_DOWNLOADS=" + (downloads ?? ""));
            }
        }

        // -----------------------------------------------------------------
        // VC++
        // -----------------------------------------------------------------
        internal static bool VisualCppInstalled()
        {
            try
            {
                string archKey = TargetArchitecture == WindowsArchitectureKind.Arm64 ? "arm64" : "x64";
                using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                           RegistryView.Registry64))
                using (var key = registry.OpenSubKey(
                           @"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\" + archKey))
                {
                    return key != null && Equals(key.GetValue("Installed"), 1) &&
                        Convert.ToInt32(key.GetValue("Minor", 0)) >= VcRedistMinimumMinor;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureVisualCpp(string root, Action<SetupProgressUpdate> progress,
            CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("下载 VC++ 运行库", DownloadMirrors.VcRedistPrimary);
            string temp = Path.Combine(Path.GetTempPath(), "basalt-vc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string installerName = TargetArchitecture == WindowsArchitectureKind.Arm64
                ? "vc_redist.arm64.exe" : "vc_redist.x64.exe";
            string installer = Path.Combine(temp, installerName);
            try
            {
                var monitor = new DownloadSpeedMonitor();
                Step(progress, 2, "正在下载 VC++ 运行库", 0.1, null, "VC++ 运行库");
                try
                {
                    FileDownloader.Download(
                        DownloadMirrors.VcRedist(),
                        installer, null, -1, cancel,
                        delegate(DownloadTick tick)
                        {
                            monitor.Report(tick.Received);
                            DownloadSlowState slow = monitor.Evaluate(true, true);
                            Bytes(progress, 2, "正在下载 VC++ 运行库", "VC++ 运行库",
                                tick.Received, tick.Total, monitor.BytesPerSecond,
                                slow == DownloadSlowState.Slow, tick.SourceName);
                        },
                        delegate(string path)
                        {
                            return IsPlausibleVcRedist(path) && VerifyMicrosoftInstaller(path);
                        });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new SetupException(InstallFailureKind.DownloadInterrupted,
                        SetupStage.VisualCpp, "下载 VC++ 运行库失败：" + ex.Message, ex,
                        ex.ToString(), FileDownloader.HostOf(DownloadMirrors.VcRedistPrimary), 0, 0);
                }

                Step(progress, 2, "正在验证安装包", 0.75, null, installerName);
                long installerBytes = 0;
                try
                {
                    installerBytes = new FileInfo(installer).Length;
                }
                catch
                {
                }
                if (installerBytes < 1024L * 1024L || installerBytes > 200L * 1024L * 1024L)
                {
                    throw new SetupException(InstallFailureKind.HashMismatch,
                        SetupStage.VisualCpp,
                        "下载的 VC++ 安装包大小异常，可能不是有效安装包。", null,
                        "vc_redist size=" + installerBytes,
                        FileDownloader.HostOf(DownloadMirrors.VcRedistPrimary), 0, 0);
                }
                if (!VerifyMicrosoftInstaller(installer))
                {
                    throw new SetupException(InstallFailureKind.Certificate, SetupStage.VisualCpp,
                        "Microsoft 安装包签名验证失败。", null, null, null, 0, 0);
                }

                Waiting(progress, 2, "等待 Windows 安装授权", "等待 Windows 安装授权",
                    installerName);
                int exitCode;
                using (var setup = Process.Start(new ProcessStartInfo(installer,
                           "/install /passive /norestart") { UseShellExecute = true }))
                {
                    if (setup == null)
                    {
                        throw new SetupException(InstallFailureKind.ProcessExit,
                            SetupStage.VisualCpp, "无法启动 VC++ 安装程序。", null, null, null, 0, 0);
                    }
                    if (!setup.WaitForExit(15 * 60 * 1000))
                    {
                        try { setup.Kill(); } catch { }
                        throw new SetupException(InstallFailureKind.StageTimeout,
                            SetupStage.VisualCpp, "Microsoft 运行库安装超时。", null, null, null, 0, 0);
                    }
                    exitCode = setup.ExitCode;
                }
                if (exitCode == 3010)
                {
                    throw new SetupException(InstallFailureKind.RestartRequired,
                        SetupStage.VisualCpp, "Microsoft 运行库已安装，需要重启 Windows。", null,
                        "vc_redist exit=3010", null, 0, 3010);
                }
                if (exitCode == 1638)
                {
                    // A newer runtime is already present; that is fine.
                    return;
                }
                if (exitCode != 0)
                {
                    throw new SetupException(InstallFailureKind.ProcessExit,
                        SetupStage.VisualCpp, "Microsoft 运行库安装失败：" + exitCode, null,
                        "vc_redist exit=" + exitCode, null, 0, exitCode);
                }
            }
            finally
            {
                DeleteDirectoryQuiet(temp);
            }
        }

        internal static bool IsPlausibleVcRedist(string installer)
        {
            try
            {
                long bytes = new FileInfo(installer).Length;
                return bytes >= 1024L * 1024L && bytes <= 200L * 1024L * 1024L;
            }
            catch
            {
                return false;
            }
        }

        internal static bool VerifyMicrosoftInstaller(string installer)
        {
            try
            {
                var check = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                    @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -NonInteractive -Command \"$s=Get-AuthenticodeSignature -LiteralPath $env:BASALT_VC_INSTALLER; " +
                    "if ($s.Status -ne 'Valid' -or $s.SignerCertificate.GetNameInfo('SimpleName',$false) -ne 'Microsoft Corporation'){exit 1}\"");
                check.UseShellExecute = false;
                check.CreateNoWindow = true;
                check.EnvironmentVariables["BASALT_VC_INSTALLER"] = installer;
                using (var verifier = Process.Start(check))
                {
                    if (verifier == null) return false;
                    if (!verifier.WaitForExit(60000))
                    {
                        try { verifier.Kill(); } catch { }
                        return false;
                    }
                    return verifier.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        // -----------------------------------------------------------------
        // uv tool
        // -----------------------------------------------------------------
        internal static string ToolCacheDirectory
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(local))
                {
                    local = Path.GetTempPath();
                }
                return Path.Combine(local, "Basalt", "cache", "tools");
            }
        }

        private static string LocateUvExecutable(string folder)
        {
            string direct = Path.Combine(folder, "uv.exe");
            if (File.Exists(direct)) return direct;
            try
            {
                string[] found = Directory.GetFiles(folder, "uv.exe", SearchOption.AllDirectories);
                if (found.Length == 0) return null;
                foreach (string path in found)
                {
                    if (path.IndexOf(".data" + Path.DirectorySeparatorChar + "scripts",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return path;
                    }
                }
                return found[0];
            }
            catch
            {
                return null;
            }
        }

        private static string EnsureUvExecutable(string folder)
        {
            string direct = Path.Combine(folder, "uv.exe");
            if (File.Exists(direct)) return direct;
            string nested = LocateUvExecutable(folder);
            if (nested == null) return null;
            if (!string.Equals(Path.GetFullPath(nested), Path.GetFullPath(direct),
                    StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(nested, direct, true);
            }
            return direct;
        }

        // SHA-256 of scripts/uv.exe in the pinned, verified Windows wheel.
        internal static bool ValidUv(string exe)
        {
            return ValidUv(exe, TargetArchitecture);
        }

        internal static bool ValidUv(string exe, WindowsArchitectureKind architecture)
        {
            if (!File.Exists(exe)) return false;
            if (!string.Equals(Hash(exe), UvExeHashFor(architecture),
                    StringComparison.OrdinalIgnoreCase)) return false;
            return WindowsArchitecture.PeArchitecture(exe) == architecture;
        }

        internal static string EnsureHostUv(Action<SetupProgressUpdate> progress, CancellationToken cancel)
        {
            bool reused;
            string cached = FindCachedUv(out reused);
            if (reused && !string.IsNullOrWhiteSpace(cached)) return cached;
            return InstallUv(progress, "", cancel);
        }

        internal static string ExtractUvFromWheel(string wheelPath, string destFolder,
            WindowsArchitectureKind architecture)
        {
            if (string.IsNullOrWhiteSpace(wheelPath) || !File.Exists(wheelPath))
                throw new FileNotFoundException("找不到随包 uv wheel。", wheelPath);
            if (!string.Equals(Hash(wheelPath), UvWheelHashFor(architecture),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("随包 uv wheel 校验失败（SHA-256 不匹配）。");
            }
            if (Directory.Exists(destFolder)) DeleteDirectoryQuiet(destFolder);
            Directory.CreateDirectory(destFolder);
            ZipFile.ExtractToDirectory(wheelPath, destFolder);
            string exe = EnsureUvExecutable(destFolder);
            if (!ValidUv(exe, architecture))
            {
                throw new InvalidDataException("随包 uv wheel 内不包含与目标架构匹配的 uv.exe。");
            }
            return exe;
        }

        internal static string FindCachedUvForTests(out bool reused)
        {
            return FindCachedUv(out reused);
        }

        private static string FindCachedUv(out bool reused)
        {
            reused = false;
            WindowsArchitectureKind architecture = TargetArchitecture;
            try
            {
                string folder = Path.Combine(ToolCacheDirectory, UvCacheFolderName(architecture));
                string exe = EnsureUvExecutable(folder);
                if (ValidUv(exe, architecture))
                {
                    reused = true;
                    return exe;
                }
                string wheel = Path.Combine(ToolCacheDirectory, UvFileNameFor(architecture));
                if (File.Exists(wheel) && string.Equals(Hash(wheel), UvWheelHashFor(architecture),
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                    Directory.CreateDirectory(folder);
                    ZipFile.ExtractToDirectory(wheel, folder);
                    exe = EnsureUvExecutable(folder);
                    if (ValidUv(exe, architecture))
                    {
                        reused = true;
                        return exe;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                    "第 3 / 8 步 · 安装工具", "无法复用安装工具缓存，将重新下载",
                    ex.ToString());
            }
            return null;
        }

        private static string InstallUv(Action<SetupProgressUpdate> progress, string operationId,
            CancellationToken cancel)
        {
            OfflineMode.AssertOutboundAllowed("下载环境安装工具（uv）", UvWheelUrlFor(TargetArchitecture));
            WindowsArchitectureKind architecture = TargetArchitecture;
            string folder = ToolCacheDirectory;
            Directory.CreateDirectory(folder);
            string wheel = Path.Combine(folder, UvFileNameFor(architecture));
            var monitor = new DownloadSpeedMonitor();
            Step(progress, 3, "正在下载环境安装工具（uv）", 0.15, null, "uv " + UvVersion);

            DownloadOutcome outcome;
            try
            {
                outcome = FileDownloader.Download(
                    DownloadMirrors.UvWheel(UvWheelRelativeFor(architecture), UvWheelUrlFor(architecture)), wheel, UvWheelHashFor(architecture), -1,
                    cancel,
                    delegate(DownloadTick tick)
                    {
                        monitor.Report(tick.Received);
                        DownloadSlowState slow = monitor.Evaluate(true, true);
                        Bytes(progress, 3, "正在下载环境安装工具（uv）", "uv " + UvVersion,
                            tick.Received, tick.Total, monitor.BytesPerSecond,
                            slow == DownloadSlowState.Slow, tick.SourceName);
                    });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InstallFailure failure = InstallFailureClassifier.Classify(ex, SetupStage.Tool);
                throw new SetupException(failure.Kind, SetupStage.Tool,
                    "下载环境安装工具失败：" + ex.Message, ex, ex.ToString(), failure.Domain,
                    failure.HttpStatus, 0);
            }
            if (!string.IsNullOrWhiteSpace(outcome.SwitchedReason))
            {
                DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境",
                    "第 3 / 8 步 · 安装工具", outcome.SwitchedReason);
            }

            Step(progress, 3, "正在校验安装工具", 0.9, null, "uv " + UvVersion);
            string extract = Path.Combine(folder, UvCacheFolderName(architecture));
            try
            {
                if (Directory.Exists(extract)) Directory.Delete(extract, true);
                Directory.CreateDirectory(extract);
                ZipFile.ExtractToDirectory(wheel, extract);
                string exe = EnsureUvExecutable(extract);
                if (!ValidUv(exe, architecture))
                {
                    throw new InvalidDataException("安装工具包里没有与当前架构匹配的 uv.exe。");
                }
                return exe;
            }
            catch (Exception ex)
            {
                throw new SetupException(InstallFailureKind.MissingFiles, SetupStage.Tool,
                    "安装工具解压失败：" + ex.Message, ex, ex.ToString(), null, 0, 0);
            }
        }

        // -----------------------------------------------------------------
        // Python environment
        // -----------------------------------------------------------------
        /// <summary>
        /// Finds an already installed CPython 3.12+ x64 before uv is allowed to
        /// download one. The search deliberately skips embedded/runtime
        /// interpreters shipped by other applications, including this
        /// launcher's own .basalt-runtime folder.
        /// </summary>
        internal static string FindSystemPython(out string version)
        {
            version = "";
            var candidates = new List<string>();

            string py = FindPyLauncher();
            if (!string.IsNullOrWhiteSpace(py))
            {
                AddFirstOutputLine(candidates, py);
            }
            AddPyLauncherList(candidates);

            foreach (string minor in new[] { "13", "14", "12" })
            {
                string key = @"SOFTWARE\Python\PythonCore\3." + minor + @"\InstallPath";
                AddRegistryPython(candidates, RegistryHive.LocalMachine, RegistryView.Registry64, key);
                AddRegistryPython(candidates, RegistryHive.CurrentUser, RegistryView.Registry64, key);
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string relative = @"Python3" + minor + @"\python.exe";
                if (!string.IsNullOrWhiteSpace(local))
                    AddCandidate(candidates, Path.Combine(local, @"Programs\Python", relative));
                if (!string.IsNullOrWhiteSpace(programFiles))
                    AddCandidate(candidates, Path.Combine(programFiles, relative));
                AddCandidate(candidates, Path.Combine(@"C:\", relative));
            }

            string where = Path.Combine(Environment.SystemDirectory, "where.exe");
            if (File.Exists(where))
            {
                CommandResult found = RunCommand(where, "python.exe", Environment.CurrentDirectory,
                    null, 10000, null);
                if (!found.TimedOut && found.ExitCode == 0)
                {
                    AddOutputLines(candidates, found.Output.ToString());
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                string candidate = candidates[i];
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string full;
                try { full = Path.GetFullPath(candidate.Trim().Trim('"')); }
                catch { continue; }
                if (!File.Exists(full) || IsUnsafeSystemPython(full)) continue;
                if (!seen.Add(full)) continue;

                string currentVersion;
                bool compatible;
                string detail;
                if (ProbeInterpreter(full, Environment.CurrentDirectory,
                        out currentVersion, out compatible, out detail) && compatible)
                {
                    version = currentVersion;
                    return full;
                }
            }
            return null;
        }

        private static void AddFirstOutputLine(List<string> candidates, string exe)
        {
            CommandResult result = RunCommand(exe,
                "-3.13 -c \"import sys;print(sys.executable)\"",
                Environment.CurrentDirectory, null, 15000, null);
            if (result.TimedOut || result.ExitCode != 0) return;
            AddOutputLines(candidates, result.Output.ToString());
        }

        private static void AddPyLauncherList(List<string> candidates)
        {
            string py = FindPyLauncher();
            if (string.IsNullOrWhiteSpace(py)) return;
            CommandResult result = RunCommand(py, "-0p", Environment.CurrentDirectory,
                null, 10000, null);
            if (result.TimedOut || result.ExitCode != 0) return;

            string[] lines = result.Output.ToString().Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int version = line.IndexOf("-V:", StringComparison.OrdinalIgnoreCase);
                if (version < 0) continue;
                int separator = line.IndexOf(' ', version);
                if (separator < 0) continue;
                string path = line.Substring(separator).Trim();
                if (path.StartsWith("*")) path = path.Substring(1).Trim();
                if (path.Length > 0) AddCandidate(candidates, path);
            }
        }

        private static string FindPyLauncher()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(local))
            {
                AddCandidate(candidates, Path.Combine(local,
                    @"Programs\Python\Launcher\py.exe"));
            }
            AddCandidate(candidates, Path.Combine(Environment.SystemDirectory, "py.exe"));
            string windows = Path.GetDirectoryName(Environment.SystemDirectory);
            if (!string.IsNullOrWhiteSpace(windows))
            {
                AddCandidate(candidates, Path.Combine(windows, "py.exe"));
            }

            string where = Path.Combine(Environment.SystemDirectory, "where.exe");
            if (File.Exists(where))
            {
                CommandResult result = RunCommand(where, "py.exe", Environment.CurrentDirectory,
                    null, 10000, null);
                if (!result.TimedOut && result.ExitCode == 0)
                {
                    AddOutputLines(candidates, result.Output.ToString());
                }
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                try
                {
                    string path = Path.GetFullPath(candidates[i].Trim().Trim('"'));
                    if (File.Exists(path)) return path;
                }
                catch
                {
                }
            }
            return null;
        }

        private static void AddOutputLines(List<string> candidates, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length > 0) AddCandidate(candidates, line.Trim('"'));
            }
        }

        private static void AddCandidate(List<string> candidates, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            candidates.Add(path);
        }

        private static void AddRegistryPython(List<string> candidates, RegistryHive hive,
            RegistryView view, string subkey)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subkey))
                {
                    if (key == null) return;
                    object executable = key.GetValue("ExecutablePath");
                    if (executable != null) AddCandidate(candidates, executable.ToString());
                    object install = key.GetValue(null);
                    if (install != null)
                    {
                        AddCandidate(candidates, Path.Combine(install.ToString(), "python.exe"));
                    }
                }
            }
            catch
            {
            }
        }

        private static bool IsUnsafeSystemPython(string path)
        {
            string lower = path.ToLowerInvariant();
            return lower.IndexOf(@"\doubao\") >= 0 ||
                lower.IndexOf("sandbox_runtime") >= 0 ||
                lower.IndexOf(@"\windowsapps\") >= 0 ||
                lower.IndexOf(@".basalt-runtime\") >= 0;
        }

        private static string CreatePythonEnvironment(string uvExe, string env, string home,
            string root, Action<SetupProgressUpdate> progress, CancellationToken cancel, bool forceManaged)
        {
            bool offline = OfflineMode.IsEnabled || IsTruthy(Environment.GetEnvironmentVariable("UV_OFFLINE"));
            string downloads = OfflineMode.IsEnabled ? "never" : Environment.GetEnvironmentVariable("UV_PYTHON_DOWNLOADS");

            string architectureLabel = WindowsArchitecture.Label(TargetArchitecture);
            string systemVersion = "";
            string systemPython = forceManaged ? null : FindSystemPython(out systemVersion);
            if (string.IsNullOrWhiteSpace(systemPython))
            {
                if (offline)
                {
                    throw new SetupException(InstallFailureKind.OfflinePolicy, SetupStage.Python,
                        "UV_OFFLINE 已启用，且本机没有可用的 Python 3.12 或更高版本的 " + architectureLabel + " 解释器。", null,
                        "UV_OFFLINE=" + Environment.GetEnvironmentVariable("UV_OFFLINE") +
                        " UV_PYTHON_DOWNLOADS=" + (downloads ?? ""), null, 0, 0);
                }
                if (string.Equals(downloads, "never", StringComparison.OrdinalIgnoreCase))
                {
                    throw new SetupException(InstallFailureKind.OfflinePolicy, SetupStage.Python,
                        "UV_PYTHON_DOWNLOADS=never，且本机没有可用的 Python 3.12 或更高版本的 " + architectureLabel + " 解释器。", null,
                        "UV_PYTHON_DOWNLOADS=never", null, 0, 0);
                }
            }

            string pythonDir = Path.Combine(home, "python");
            string cacheDir = Path.Combine(home, "cache");
            Directory.CreateDirectory(pythonDir);
            Directory.CreateDirectory(cacheDir);
            Directory.CreateDirectory(Path.GetDirectoryName(env));

            var envVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "UV_PYTHON_INSTALL_DIR", pythonDir },
                { "UV_CACHE_DIR", cacheDir },
                { "UV_NO_CONFIG", "1" }
            };
            if (!string.IsNullOrWhiteSpace(downloads))
            {
                envVars["UV_PYTHON_DOWNLOADS"] = downloads;
            }

            string configuredMirror = Environment.GetEnvironmentVariable(
                "UV_PYTHON_INSTALL_MIRROR");
            string managedSource = string.IsNullOrWhiteSpace(configuredMirror)
                ? "npmmirror 国内镜像"
                : "自定义 Python 镜像";
            envVars["UV_PYTHON_INSTALL_MIRROR"] = string.IsNullOrWhiteSpace(configuredMirror)
                ? DownloadMirrors.PythonStandaloneMirror
                : configuredMirror;

            bool sawExtract = false;
            bool sawInterpreter = false;
            bool sawDownloaded = false;
            long downloadBytes = 0;
            var downloadClock = Stopwatch.StartNew();
            string activeSource = managedSource;
            CommandResult result = null;
            bool usedSystem = false;

            Action<string> onLine = delegate(string line)
            {
                string text = line ?? "";
                if (text.IndexOf("Downloading", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    long size = ParseDownloadSize(text);
                    if (size > 0) downloadBytes = size;
                    Step(progress, 4, "正在从 " + activeSource + " 下载 Python 3.13", 0.35,
                        null, "Python 3.13", activeSource);
                }
                else if (text.IndexOf("Downloaded", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         !sawDownloaded)
                {
                    sawDownloaded = true;
                    double seconds = Math.Max(0.1, downloadClock.Elapsed.TotalSeconds);
                    double speed = downloadBytes > 0 ? downloadBytes / seconds : 0;
                    if (downloadBytes > 0)
                    {
                        Bytes(progress, 4, "Python 3.13 下载完成", "Python 3.13",
                            downloadBytes, downloadBytes, speed, false, activeSource);
                    }
                    else
                    {
                        Step(progress, 4, "Python 3.13 下载完成", 0.55,
                            "用时 " + seconds.ToString("0.0", CultureInfo.InvariantCulture) +
                            " 秒", "Python 3.13", activeSource);
                    }
                }
                else if (text.IndexOf("Extract", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         !sawExtract)
                {
                    sawExtract = true;
                    Step(progress, 4, "正在解压 Python", 0.6, null, "Python 3.13");
                }
                else if (text.IndexOf("Using CPython", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         !sawInterpreter)
                {
                    sawInterpreter = true;
                    Step(progress, 4, "正在创建 Basalt 的 Python 环境", 0.8, null,
                        ExtractUsing(text));
                }
            };

            if (!string.IsNullOrWhiteSpace(systemPython))
            {
                usedSystem = true;
                activeSource = "本机 Python " + systemVersion;
                Step(progress, 4, "已找到系统 Python " + systemVersion + "，正在创建环境",
                    0.2, null, activeSource, activeSource);
                result = RunCommand(uvExe,
                    "venv --no-config --python " + Quote(systemPython) + " " + Quote(env),
                    root, envVars, 5 * 60 * 1000, onLine, cancel);
                if (result.ExitCode != 0)
                {
                    DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                        "第 4 / 8 步 · Python",
                        "系统 Python 创建环境失败，改用 Basalt 管理的 Python",
                        Tail(result.AllText, 500));
                    DeleteDirectoryQuiet(env);
                    usedSystem = false;
                }
            }

            if (!usedSystem)
            {
                activeSource = managedSource;
                downloadClock.Restart();
                sawExtract = false;
                sawInterpreter = false;
                sawDownloaded = false;
                downloadBytes = 0;
                Step(progress, 4, "正在从 " + activeSource + " 下载 Python 3.13", 0.2,
                    null, "Python 3.13", activeSource);
                result = RunCommand(uvExe,
                    "venv --no-config --managed-python --python 3.13 " + Quote(env),
                    root, envVars, 10 * 60 * 1000, onLine, cancel);

                if ((result.ExitCode != 0 || result.TimedOut) &&
                    (result.TimedOut || LooksLikeNetwork(result.AllText)))
                {
                    DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                        "第 4 / 8 步 · Python",
                        result.TimedOut
                            ? "国内 Python 镜像超时，正在切换原始源重试"
                            : "国内 Python 镜像未完成，正在切换原始源重试",
                        Tail(result.AllText, 500));
                    DeleteDirectoryQuiet(env);
                    envVars.Remove("UV_PYTHON_INSTALL_MIRROR");
                    activeSource = "astral.sh";
                    downloadClock.Restart();
                    sawExtract = false;
                    sawInterpreter = false;
                    sawDownloaded = false;
                    downloadBytes = 0;
                    Step(progress, 4, "国内镜像未完成，正在切换原始源", 0.2,
                        null, "Python 3.13", activeSource);
                    result = RunCommand(uvExe,
                        "venv --no-config --managed-python --python 3.13 " + Quote(env),
                        root, envVars, 20 * 60 * 1000, onLine, cancel);
                }
            }

            string output = result == null ? "" : result.AllText;
            if (result == null)
            {
                throw new SetupException(InstallFailureKind.ProcessExit, SetupStage.Python,
                    "没有执行 Python 环境安装。", null, output, null, 0, 0);
            }
            if (result.TimedOut)
            {
                throw new SetupException(InstallFailureKind.StageTimeout, SetupStage.Python,
                    "创建 Python 环境超时。", null, output, null, 0, 0);
            }
            if (result.ExitCode != 0)
            {
                bool offlineError = output.IndexOf("UV_OFFLINE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    output.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0;
                InstallFailureKind kind = offlineError
                    ? InstallFailureKind.OfflinePolicy
                    : (LooksLikeNetwork(output)
                        ? InstallFailureKind.DownloadTimeout
                        : InstallFailureKind.ProcessExit);
                throw new SetupException(kind, SetupStage.Python,
                    "创建 Python 环境失败：" + Tail(output, 1200), null, output,
                    activeSource, 0, result.ExitCode);
            }

            string python = ManagedPython(env);
            if (!File.Exists(python) || !File.Exists(Path.Combine(env, "pyvenv.cfg")))
            {
                throw new SetupException(InstallFailureKind.CorruptEnvironment, SetupStage.Python,
                    "创建 Python 环境后缺少解释器或 pyvenv.cfg。", null, output, null, 0, 0);
            }
            Step(progress, 4, "已创建 Basalt 的 Python 环境", 1,
                usedSystem
                    ? "已复用系统 Python " + systemVersion
                    : (sawDownloaded ? "已下载 Python 3.13（" + activeSource + "）" : null),
                usedSystem ? "Python " + systemVersion : "Python 3.13");
            DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境",
                "第 4 / 8 步 · Python", "来源 " + activeSource + Environment.NewLine +
                Tail(output, 400));
            return python;
        }

        private static long ParseDownloadSize(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return 0;
            int open = line.IndexOf('(');
            if (open < 0) return 0;
            int close = line.IndexOf("MiB", open + 1, StringComparison.OrdinalIgnoreCase);
            if (close <= open + 1) return 0;
            string value = line.Substring(open + 1, close - open - 1).Trim();
            double mib;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out mib)) return 0;
            return (long)(mib * 1024 * 1024);
        }

        private static string ExtractUsing(string line)
        {
            int index = line.IndexOf("Using CPython", StringComparison.OrdinalIgnoreCase);
            if (index < 0) return "Python 3.13";
            string text = line.Substring(index);
            int at = text.IndexOf(" interpreter", StringComparison.OrdinalIgnoreCase);
            if (at > 0) text = text.Substring(0, at);
            return text.Trim();
        }

        // -----------------------------------------------------------------
        // Dependencies and CUDA packages
        // -----------------------------------------------------------------
        private static void InstallRequirements(string uvExe, string python, string root,
            string requirements, Action<SetupProgressUpdate> progress, string operationId, CancellationToken cancel,
            bool stagedUpdate)
        {
            string manifest = Path.GetFileName(requirements);
            Step(progress, 5, "正在读取 Python 依赖列表", 0.1, null, manifest);
            bool isReqTxt = string.Equals(manifest, "requirements.txt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(manifest, "requirements-windows.txt", StringComparison.OrdinalIgnoreCase);
            int count = isReqTxt ? CountRequirements(requirements) : 0;
            Step(progress, 5, "正在准备 Python 依赖", 0.25, null,
                count > 0 ? count + " 个依赖" : manifest);
            string installFile = requirements;
            string strippedTemp = null;
            try
            {
                if (isReqTxt && TryStripRequirementHashes(requirements, out strippedTemp))
                {
                    installFile = strippedTemp;
                }
                InstallPackages(uvExe, python, root, "-r " + Quote(installFile), progress, 5,
                    "Python 依赖", operationId, 0.35, 0.95, cancel, null, stagedUpdate && !isReqTxt);
            }
            finally
            {
                if (!string.IsNullOrEmpty(strippedTemp))
                {
                    try { File.Delete(strippedTemp); } catch { }
                }
            }
            Step(progress, 5, "Python 依赖已安装", 1, "Python 依赖已安装",
                count > 0 ? count + " 个依赖" : null);
        }

        private static bool TryStripRequirementHashes(string requirements, out string tempPath)
        {
            tempPath = null;
            try
            {
                string rawText = File.ReadAllText(requirements, Encoding.UTF8);
                if (rawText.IndexOf("--hash=", StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
                var lines = new List<string>();
                foreach (string raw in rawText.Split('\n'))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int hashIdx = line.IndexOf("--hash=", StringComparison.OrdinalIgnoreCase);
                    if (hashIdx >= 0) line = line.Substring(0, hashIdx).Trim();
                    if (line.EndsWith("\\", StringComparison.Ordinal))
                        line = line.TrimEnd('\\').Trim();
                    if (line.Length > 0 && !line.StartsWith("--", StringComparison.Ordinal))
                        lines.Add(line);
                }
                if (lines.Count == 0) return false;
                tempPath = Path.Combine(Path.GetTempPath(),
                    "basalt-req-" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllLines(tempPath, lines.ToArray(), new UTF8Encoding(false));
                return true;
            }
            catch
            {
                tempPath = null;
                return false;
            }
        }

        private static int CountRequirements(string requirements)
        {
            try
            {
                int count = 0;
                foreach (string raw in File.ReadAllLines(requirements))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    count++;
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private static void InstallCuda(string uvExe, string python, string root,
            Action<SetupProgressUpdate> progress, string operationId, CancellationToken cancel, bool stagedUpdate)
        {
            Step(progress, 6, "正在检查 CUDA 运行库", 0.1, null, "cudart / cuBLAS");
            if (TargetArchitecture == WindowsArchitectureKind.Arm64)
            {
                // Windows ARM64 requires CUDA 13.4+ (RTX Spark sm_121). Download
                // the exact win_arm64 wheels with their known SHA-256 and sizes,
                // then install those verified local files without index access.
                Step(progress, 6, "正在下载 CUDA 运行库或显卡加速组件（cuBLAS）", 0.2, null,
                    "nvidia-cuda-runtime " + CudaRuntimeVersionArm64 + " · nvidia-cublas " + CublasVersionArm64);
                string cache = Path.Combine(ToolCacheDirectory, "cuda-arm64");
                Directory.CreateDirectory(cache);
                string runtime = DownloadVerifiedArm64Wheel(cache,
                    "nvidia_cuda_runtime-13.5.76-py3-none-win_arm64.whl",
                    Arm64CudaRuntimeWheelRelative, Arm64CudaRuntimeWheelUrl,
                    Arm64CudaRuntimeWheelHash, Arm64CudaRuntimeWheelSize,
                    "cudart " + CudaRuntimeVersionArm64, progress, cancel, 0.2, 0.34);
                string cublas = DownloadVerifiedArm64Wheel(cache,
                    "nvidia_cublas-13.7.0.27-py3-none-win_arm64.whl",
                    Arm64CublasWheelRelative, Arm64CublasWheelUrl,
                    Arm64CublasWheelHash, Arm64CublasWheelSize,
                    "cuBLAS " + CublasVersionArm64, progress, cancel, 0.34, 0.86);
                string nvrtc = DownloadVerifiedArm64Wheel(cache,
                    "nvidia_cuda_nvrtc-13.5.79-py3-none-win_arm64.whl",
                    Arm64NvrtcWheelRelative, Arm64NvrtcWheelUrl,
                    Arm64NvrtcWheelHash, Arm64NvrtcWheelSize,
                    "nvrtc " + CudaNvrtcVersionArm64, progress, cancel, 0.86, 0.94);
                Step(progress, 6, "正在安装 CUDA 运行库", 0.96, null, "本地已校验安装包");
                InstallPackages(uvExe, python, root,
                    "--no-index --no-deps " + Quote(runtime) + " " + Quote(cublas) + " " + Quote(nvrtc),
                    progress, 6, "CUDA 运行库", operationId, 0.96, 0.99, cancel,
                    new List<DownloadEndpoint>
                    {
                        new DownloadEndpoint("本地已校验安装包", "", false)
                    });
                Step(progress, 6, "CUDA 组件已安装", 1, null, "cudart / cuBLAS");
                return;
            }
            Step(progress, 6, "正在下载 CUDA 运行库或显卡加速组件（cuBLAS）", 0.35, null,
                "nvidia-cuda-runtime " + CudaRuntimeVersion + " · nvidia-cublas " + CublasVersion);
            InstallPackages(uvExe, python, root,
                "--reinstall-package nvidia-cuda-runtime --reinstall-package nvidia-cublas " +
                "nvidia-cuda-runtime==" + CudaRuntimeVersion + " nvidia-cublas==" + CublasVersion,
                progress, 6, "CUDA 运行库", operationId, 0.4, 0.85, cancel,
                DownloadMirrors.CudaPypiIndexes(), stagedUpdate);
            Step(progress, 6, "CUDA 组件已安装", 0.9, null, "cudart / cuBLAS");
        }

        private static string DownloadVerifiedArm64Wheel(string folder, string fileName,
            string relative, string url, string sha256, long expectedSize, string label,
            Action<SetupProgressUpdate> progress, CancellationToken cancel, double start, double end)
        {
            string destination = Path.Combine(folder, fileName);
            if (File.Exists(destination) &&
                new FileInfo(destination).Length == expectedSize &&
                string.Equals(Hash(destination), sha256, StringComparison.OrdinalIgnoreCase))
            {
                return destination;
            }
            OfflineMode.AssertOutboundAllowed("下载 CUDA 运行库", url);
            var monitor = new DownloadSpeedMonitor();
            try
            {
                FileDownloader.Download(
                    DownloadMirrors.UvWheel(relative, url), destination, sha256, expectedSize,
                    cancel,
                    delegate(DownloadTick tick)
                    {
                        monitor.Report(tick.Received);
                        DownloadSlowState slow = monitor.Evaluate(true, true);
                        double fraction = tick.Total > 0
                            ? Math.Min(1.0, (double)tick.Received / tick.Total) : 0;
                        Bytes(progress, 6, "正在下载 CUDA 运行库", label,
                            tick.Received, tick.Total > 0 ? tick.Total : expectedSize,
                            monitor.BytesPerSecond, slow == DownloadSlowState.Slow, tick.SourceName);
                        if (end > start)
                        {
                            Step(progress, 6, "正在下载 CUDA 运行库", start + (end - start) * fraction,
                                null, label, tick.SourceName);
                        }
                    });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new SetupException(InstallFailureKind.DownloadInterrupted, SetupStage.Cuda,
                    "下载 " + label + " 失败：" + ex.Message, ex, ex.ToString(),
                    FileDownloader.HostOf(url), 0, 0);
            }
            return destination;
        }

        private static void InstallPackages(string uvExe, string python, string root,
            string packageArgs, Action<SetupProgressUpdate> progress, int step, string component,
            string operationId, double start, double end, CancellationToken cancel,
            IList<DownloadEndpoint> indexOverride = null, bool preferCache = false)
        {
            var indexes = indexOverride ?? DownloadMirrors.PypiIndexes();
            string forcedIndex = Environment.GetEnvironmentVariable("UV_DEFAULT_INDEX");
            if (string.IsNullOrWhiteSpace(forcedIndex))
            {
                forcedIndex = Environment.GetEnvironmentVariable("UV_INDEX");
            }
            bool noIndex = OfflineMode.IsEnabled || IsTruthy(Environment.GetEnvironmentVariable("UV_NO_INDEX"));
            if (!noIndex)
            {
                bool localOnly = packageArgs != null &&
                    packageArgs.IndexOf("--no-index", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!localOnly)
                {
                    OfflineMode.AssertOutboundAllowed("安装 " + component, packageArgs);
                }
            }
            var attempts = new List<string>();
            CommandResult last = null;
            string lastIndexName = "";
            string lastIndexUrl = "";

            int count = noIndex || !string.IsNullOrWhiteSpace(forcedIndex) ? 1 : indexes.Count;
            for (int i = 0; i < count; i++)
            {
                string indexUrl = "";
                string indexName;
                if (noIndex)
                {
                    indexName = "仅缓存（UV_NO_INDEX）";
                }
                else if (!string.IsNullOrWhiteSpace(forcedIndex))
                {
                    indexUrl = forcedIndex;
                    indexName = "环境变量指定的索引";
                }
                else
                {
                    indexUrl = indexes[i].Url;
                    indexName = indexes[i].Name;
                }

                string args = "pip install --no-config --python " + Quote(python);
                if (!string.IsNullOrWhiteSpace(indexUrl))
                {
                    args += " --index-url " + Quote(indexUrl);
                }
                args += " " + packageArgs;

                // The new venv remains isolated by manifest, lock and architecture.
                // Try the selected index's wheel cache without refreshing metadata.
                if (preferCache && i == 0 && !noIndex)
                {
                    Step(progress, step, "正在检查本机依赖缓存", start, null, component);
                    var elapsed = Stopwatch.StartNew();
                    CommandResult cached = RunCommand(uvExe, args + " --offline --no-build", root,
                        null, 30000, null, cancel);
                    bool hit = !cached.TimedOut && cached.ExitCode == 0;
                    DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境", component,
                        (hit ? "已使用本机依赖缓存" : "缓存安装未完成，继续常规安装") +
                        " · " + elapsed.ElapsedMilliseconds + " ms");
                    if (hit)
                    {
                        Step(progress, step, "已从本机缓存安装 " + component, end, "已复用本机依赖缓存", component);
                        return;
                    }
                    Step(progress, step, "正在安装 " + component, start, null, component, indexName);
                }
                if (i > 0)
                {
                    Step(progress, step, "正在切换到" + indexName, null, null, component);
                    DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境",
                        "第 " + step + " / 8 步 · 下载来源",
                        "切换到" + indexName + "：" + indexUrl);
                }

                string currentPackage = component;
                double sub = start;
                lastIndexName = indexName;
                lastIndexUrl = indexUrl;
                CommandResult result = RunCommand(uvExe, args, root, null, 60 * 60 * 1000,
                    delegate(string line)
                    {
                        string text = (line ?? "").Trim();
                        if (text.Length == 0) return;
                        string package = ParsePackageName(text);
                        if (!string.IsNullOrWhiteSpace(package)) currentPackage = package;
                        if (text.IndexOf("Prepared", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            sub = Math.Max(sub, start + (end - start) * 0.75);
                        }
                        else if (text.IndexOf("Installed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 text.IndexOf("Audited", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            sub = end;
                        }
                        else if (text.IndexOf("Resolved", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            sub = Math.Max(sub, start + (end - start) * 0.35);
                        }
                        else if (text.IndexOf("Downloading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 text.IndexOf("Preparing", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            sub = Math.Max(sub, start + (end - start) * 0.55);
                        }
                        Step(progress, step, "正在安装 " + component, sub, null, currentPackage,
                            indexName);
                    }, cancel);
                last = result;
                if (result.TimedOut)
                {
                    attempts.Add(indexName + ": 超时");
                    DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                        "第 " + step + " / 8 步 · 下载来源",
                        indexName + " 超时，尝试下一个来源", Tail(result.AllText, 600));
                    if (i + 1 < count)
                    {
                        Step(progress, step, "当前来源超时，正在切换到下一个来源", null, null,
                            component);
                        continue;
                    }
                    throw new SetupException(InstallFailureKind.StageTimeout, StepStage(step),
                        "安装 " + component + " 超时。", null, result.AllText,
                        FileDownloader.HostOf(indexUrl), 0, 0);
                }
                if (result.ExitCode == 0)
                {
                    if (i > 0)
                    {
                        DiagnosticsLog.Info(DiagnosticsArea.Environment, "安装 Basalt 环境",
                            "第 " + step + " / 8 步 · 下载来源", "使用" + indexName + "完成");
                    }
                    Step(progress, step, "正在安装 " + component, end, null, currentPackage,
                        indexName);
                    return;
                }

                attempts.Add(indexName + ": " + Tail(result.AllText, 300));
                if (!ShouldTryNextIndex(result.AllText))
                {
                    throw new SetupException(InstallFailureKind.ProcessExit, StepStage(step),
                        "安装 " + component + " 失败：" + Tail(result.AllText, 1200), null,
                        result.AllText, FileDownloader.HostOf(indexUrl), 0, result.ExitCode);
                }
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                    "第 " + step + " / 8 步 · 下载来源",
                    indexName + " 未完成，尝试下一个来源", Tail(result.AllText, 600));
            }

            string detail = last == null ? "" : last.AllText;
            int status = HttpStatusFromText(detail);
            InstallFailureKind kind = status == 403
                ? InstallFailureKind.HttpForbidden
                : (status == 429 ? InstallFailureKind.HttpRateLimited :
                    (IsMirrorUnavailableOutput(detail)
                        ? InstallFailureKind.ProcessExit : InstallFailureKind.DownloadTimeout));
            throw new SetupException(kind, StepStage(step),
                "所有下载来源都未完成：" + string.Join("；", attempts.ToArray()), null,
                detail + Environment.NewLine + "尝试过的来源：" + string.Join("；", attempts.ToArray()),
                FileDownloader.HostOf(lastIndexUrl), status, 0);
        }

        internal static bool ShouldTryNextIndex(string text)
        {
            return LooksLikeNetwork(text) || IsMirrorUnavailableOutput(text);
        }

        private static bool IsMirrorUnavailableOutput(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] markers =
            {
                "was not found in the package registry",
                "there is no version of",
                "no versions of",
                "404 not found",
                "status code: 404"
            };
            for (int i = 0; i < markers.Length; i++)
            {
                if (text.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string ParsePackageName(string line)
        {
            string[] markers = { "Downloading ", "Preparing ", "Installing ", "Downloaded " };
            for (int i = 0; i < markers.Length; i++)
            {
                int index = line.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                string text = line.Substring(index + markers[i].Length).Trim();
                int space = text.IndexOf(' ');
                if (space > 0) text = text.Substring(0, space);
                text = text.Trim('(', ')', '…', '.');
                if (text.Length > 0 && text.Length < 80) return text;
            }
            return null;
        }

        private static SetupStage StepStage(int step)
        {
            if (step >= 6) return SetupStage.Cuda;
            if (step == 5) return SetupStage.Dependencies;
            if (step == 4) return SetupStage.Python;
            if (step == 3) return SetupStage.Tool;
            if (step == 2) return SetupStage.VisualCpp;
            return SetupStage.Check;
        }

        private static bool LooksLikeNetwork(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] markers =
            {
                "error sending request", "failed to download", "timed out", "timeout",
                "connection", "dns error", "certificate", "tcp connect", "network",
                "unable to connect", "connection reset", "403", "forbidden", "502", "503", "504", "429"
            };
            for (int i = 0; i < markers.Length; i++)
            {
                if (text.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        // -----------------------------------------------------------------
        // Probes
        // -----------------------------------------------------------------
        private static bool ProbeInterpreter(string python, string workingDirectory,
            out string version, out bool compatible, out string detail)
        {
            version = "";
            compatible = false;
            detail = "";
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "PYTHONNOUSERSITE", "1" },
                { "PYTHONIOENCODING", "utf-8" }
            };
            CommandResult result = RunCommand(python,
                "-B -c \"import sys,struct,platform,sysconfig;print('%d.%d.%d|%d|%s|%s' % (sys.version_info[0],sys.version_info[1],sys.version_info[2],struct.calcsize('P')*8,sysconfig.get_platform(),platform.machine()))\"",
                workingDirectory, variables, 90000, null);
            if (result.TimedOut)
            {
                detail = "解释器启动超时。";
                return false;
            }
            if (result.ExitCode != 0)
            {
                detail = "解释器无法运行：" + Tail(result.AllText, 400);
                return false;
            }
            string line = FirstLine(result.Output.ToString());
            string[] parts = line.Split('|');
            if (parts.Length < 2)
            {
                detail = "解释器返回了无法识别的版本信息。";
                return false;
            }
            version = parts[0].Trim();
            int bits;
            int.TryParse(parts[1].Trim(), out bits);
            string platformTag = parts.Length > 2 ? parts[2].Trim() : "";
            string machine = parts.Length > 3 ? parts[3].Trim() : "";
            string[] numbers = version.Split('.');
            int major = 0, minor = 0;
            if (numbers.Length >= 2)
            {
                int.TryParse(numbers[0], out major);
                int.TryParse(numbers[1], out minor);
            }
            WindowsArchitectureKind architecture = TargetArchitecture;
            compatible = CompatiblePython(major, minor, bits, platformTag, machine, architecture);
            if (!compatible)
            {
                string detected = string.IsNullOrWhiteSpace(platformTag) && string.IsNullOrWhiteSpace(machine)
                    ? WindowsArchitecture.Label(PythonPlatformToArchitecture(platformTag, machine))
                    : (platformTag + (string.IsNullOrWhiteSpace(machine) ? "" : " / " + machine)).Trim();
                detail = "版本 " + version + "（" + bits + " 位，" + detected + "），需要 " +
                    WindowsArchitecture.Label(architecture) + "；";
            }
            return true;
        }

        internal static bool CompatiblePython(int major, int minor, int bits)
        {
            return CompatiblePython(major, minor, bits, TargetArchitecture);
        }

        internal static bool CompatiblePython(int major, int minor, int bits,
            WindowsArchitectureKind architecture)
        {
            if (major != 3 || minor < 12 || bits != 64) return false;
            return architecture == WindowsArchitectureKind.X64 ||
                architecture == WindowsArchitectureKind.Arm64;
        }

        internal static bool CompatiblePython(int major, int minor, int bits,
            string platformTag, string machine, WindowsArchitectureKind architecture)
        {
            if (!CompatiblePython(major, minor, bits, architecture)) return false;
            return PythonPlatformMatches(platformTag, machine, architecture);
        }

        internal static bool PythonPlatformMatches(string platformTag, string machine,
            WindowsArchitectureKind architecture)
        {
            string tag = (platformTag ?? "").Trim().ToLowerInvariant();
            string cpu = (machine ?? "").Trim().ToLowerInvariant();
            if (architecture == WindowsArchitectureKind.X64)
            {
                bool platformOk = tag.Length == 0 || tag.IndexOf("amd64", StringComparison.Ordinal) >= 0 ||
                    tag.IndexOf("x86_64", StringComparison.Ordinal) >= 0 ||
                    tag.IndexOf("x64", StringComparison.Ordinal) >= 0;
                bool machineOk = cpu.Length == 0 || cpu == "amd64" || cpu == "x86_64" ||
                    cpu == "x64";
                return platformOk && machineOk &&
                    (tag.Length > 0 || cpu.Length > 0) &&
                    tag.IndexOf("arm", StringComparison.Ordinal) < 0 &&
                    cpu.IndexOf("arm", StringComparison.Ordinal) < 0 &&
                    cpu.IndexOf("aarch", StringComparison.Ordinal) < 0;
            }
            if (architecture == WindowsArchitectureKind.Arm64)
            {
                bool platformOk = tag.Length == 0 || tag.IndexOf("arm64", StringComparison.Ordinal) >= 0 ||
                    tag.IndexOf("aarch64", StringComparison.Ordinal) >= 0;
                bool machineOk = cpu.Length == 0 || cpu == "arm64" || cpu == "aarch64";
                return platformOk && machineOk && (tag.Length > 0 || cpu.Length > 0);
            }
            return false;
        }

        internal static WindowsArchitectureKind PythonPlatformToArchitecture(string platformTag, string machine)
        {
            string tag = (platformTag ?? "").Trim().ToLowerInvariant();
            string cpu = (machine ?? "").Trim().ToLowerInvariant();
            if (tag.IndexOf("arm64", StringComparison.Ordinal) >= 0 ||
                tag.IndexOf("aarch64", StringComparison.Ordinal) >= 0 ||
                cpu == "arm64" || cpu == "aarch64")
                return WindowsArchitectureKind.Arm64;
            if (tag.IndexOf("amd64", StringComparison.Ordinal) >= 0 ||
                tag.IndexOf("x86_64", StringComparison.Ordinal) >= 0 ||
                cpu == "amd64" || cpu == "x86_64")
                return WindowsArchitectureKind.X64;
            return WindowsArchitectureKind.Unknown;
        }

        private static bool CanReuse(string python, string package, string root)
        {
            if (!File.Exists(python) ||
                !File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(python)), "pyvenv.cfg")))
                return false;
            try
            {
                string version, detail;
                bool compatible;
                return ProbeInterpreter(python, root, out version, out compatible, out detail) &&
                    compatible && ProbeModules(python, package, out detail) && CheckCuda(python, root).Ready;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
            catch (IOException) { return false; }
        }

        /// <summary>
        /// Compares exact version pins from pyproject.toml ([project].dependencies,
        /// PEP 621 / PEP 508) or legacy requirements.txt against the installed
        /// distributions, then imports the service modules. Extras are stripped
        /// before lookup. Lines carrying an environment marker are skipped here
        /// because evaluating markers needs packaging (not shipped by Basalt);
        /// the module imports below still cover the packages that matter at runtime.
        /// </summary>
        internal static bool ProbeModules(string python, string workingDirectory, out string detail)
        {
            detail = "";
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "PYTHONNOUSERSITE", "1" },
                { "PYTHONIOENCODING", "utf-8" }
            };
            const string pinPattern = @"^([A-Za-z0-9_.-]+)(?:\[[^\]]*\])?\s*==\s*([^,\s;]+)$";
            string script =
                "import importlib.metadata as md, pathlib, re, sys, tomllib; " +
                "project=pathlib.Path('pyproject.toml'); req=pathlib.Path('requirements.txt'); wreq=pathlib.Path('requirements-windows.txt'); " +
                "src='pyproject' if project.is_file() else ('req' if req.is_file() else ('wreq' if wreq.is_file() else '')); " +
                "lines=tomllib.loads(project.read_text(encoding='utf-8-sig')).get('project',{}).get('dependencies',[]) if src=='pyproject' else " +
                "(req.read_text(encoding='utf-8-sig').splitlines() if src=='req' else (wreq.read_text(encoding='utf-8-sig').splitlines() if src=='wreq' else [])); " +
                "pat=re.compile(r'" + pinPattern + "'); " +
                "pins=[m.groups() for s in [raw.split('#',1)[0].split('--',1)[0].strip() for raw in lines] if s and ';' not in s for m in [pat.match(s)] if m]; " +
                "norm=lambda n: re.sub(r'[-_.]+','-',n).lower(); " +
                "vers={norm(d.metadata.get('Name')): d.version for d in md.distributions() if d.metadata and d.metadata.get('Name')}; " +
                "bad=[n+'=='+v+' ('+('found '+vers[k] if k in vers else 'not installed')+')' for n,v in pins for k in [norm(n)] if vers.get(k)!=v]; " +
                "bad and sys.exit('Version mismatch: '+', '.join(bad)); " +
                "import jinja2, numpy, PIL, pypdf, psutil, regex, serve.server; " +
                "(src!='wreq' or any(norm(n)=='pyyaml' for n,_ in pins)) and __import__('yaml'); " +
                "pathlib.Path('serve/engine/modelfile.py').is_file() and __import__('serve.engine.modelfile')";
            CommandResult result = RunCommand(python,
                "-B -c \"" + script + "\"",
                workingDirectory, variables, 5 * 60 * 1000, null);
            if (result.TimedOut)
            {
                detail = "服务依赖导入超时。";
                return false;
            }
            detail = result.AllText;
            return result.ExitCode == 0;
        }

        private static List<string> LibraryDirectories(string python)
        {
            var dirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(python))
            {
                try
                {
                    string env = Path.GetDirectoryName(Path.GetDirectoryName(python));
                    string libs = Path.Combine(env, "Lib", "site-packages", "nvidia");
                    if (Directory.Exists(libs))
                    {
                        dirs.AddRange(Directory.GetFiles(libs, "*.dll", SearchOption.AllDirectories)
                            .Select(Path.GetDirectoryName)
                            .Where(delegate(string value) { return !string.IsNullOrWhiteSpace(value); })
                            .Distinct(StringComparer.OrdinalIgnoreCase));
                    }
                }
                catch
                {
                }
            }
            string cudaPath = Environment.GetEnvironmentVariable("CUDA_PATH");
            if (!string.IsNullOrWhiteSpace(cudaPath))
            {
                string bin = Path.Combine(cudaPath, "bin");
                if (TargetArchitecture == WindowsArchitectureKind.Arm64)
                {
                    // Windows-on-Arm CUDA toolkit stores ARM64 DLLs in bin\arm64;
                    // x64 toolkit stores them in bin\x86_64. Keep bin as fallback.
                    string arm64 = Path.Combine(bin, "arm64");
                    if (Directory.Exists(arm64)) dirs.Add(arm64);
                }
                else
                {
                    string x64 = Path.Combine(bin, "x86_64");
                    if (Directory.Exists(x64)) dirs.Add(x64);
                }
                if (Directory.Exists(bin)) dirs.Add(bin);
            }
            return dirs;
        }

        internal static CudaLoadResult CheckCuda(string python, string root)
        {
            var result = new CudaLoadResult();
            var dirs = LibraryDirectories(python);
            var files = new List<string>();
            var missing = new List<string>();
            var mismatched = new List<string>();
            WindowsArchitectureKind architecture = TargetArchitecture;
            string expectedLabel = WindowsArchitecture.Label(architecture);
            string env = Path.GetDirectoryName(Path.GetDirectoryName(python)) + Path.DirectorySeparatorChar;
            foreach (string name in new[] { "cudart64_13.dll", "cublasLt64_13.dll", "cublas64_13.dll" })
            {
                string file = null;
                foreach (string dir in dirs)
                {
                    string candidate = Path.Combine(dir, name);
                    if (!File.Exists(candidate)) continue;
                    WindowsArchitectureKind pe = WindowsArchitecture.PeArchitecture(candidate);
                    if (pe != architecture)
                    {
                        string entry = name + "（" + WindowsArchitecture.Label(pe) + "）";
                        if (!mismatched.Contains(entry)) mismatched.Add(entry);
                        continue;
                    }
                    file = candidate;
                    break;
                }
                if (file == null)
                {
                    if (mismatched.Count == 0 || !mismatched.Exists(delegate(string item)
                        { return item.StartsWith(name + "（", StringComparison.Ordinal); }))
                        missing.Add(name);
                }
                else
                {
                    files.Add(file);
                    if (!file.StartsWith(env, StringComparison.OrdinalIgnoreCase)) result.ReusedToolkit = true;
                }
            }
            if (files.Count != 3)
            {
                var parts = new List<string>();
                if (missing.Count > 0)
                    parts.Add("缺少 CUDA 13 运行库：" + string.Join("、", missing));
                if (mismatched.Count > 0)
                    parts.Add("架构不匹配（需要 " + expectedLabel + "）：" + string.Join("、", mismatched));
                result.Detail = string.Join("；", parts.ToArray());
                return result;
            }

            string script = Path.Combine(Path.GetTempPath(),
                "basalt-cuda-check-" + Guid.NewGuid().ToString("N") + ".py");
            try
            {
                var text = new StringBuilder();
                text.AppendLine("import os, sys, ctypes");
                text.AppendLine("dirs = [");
                foreach (string dir in dirs)
                {
                    text.AppendLine("    r" + Quote(dir) + ",");
                }
                text.AppendLine("]");
                text.AppendLine("handles = []");
                text.AppendLine("for d in dirs:");
                text.AppendLine("    if os.path.isdir(d):");
                text.AppendLine("        try: handles.append(os.add_dll_directory(d))");
                text.AppendLine("        except Exception: pass");
                text.AppendLine("        os.environ['PATH'] = d + os.pathsep + os.environ.get('PATH','')");
                text.AppendLine("files = [");
                foreach (string file in files)
                {
                    text.AppendLine("    r" + Quote(file) + ",");
                }
                text.AppendLine("]");
                text.AppendLine("loaded = []");
                text.AppendLine("for f in files:");
                text.AppendLine("    handles.append(ctypes.WinDLL(f))");
                text.AppendLine("    loaded.append(os.path.basename(f))");
                text.AppendLine("print('CUDA_OK ' + ' '.join(loaded))");
                File.WriteAllText(script, text.ToString(), new UTF8Encoding(false));

                var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "PYTHONNOUSERSITE", "1" },
                    { "PYTHONIOENCODING", "utf-8" }
                };
                CommandResult run = RunCommand(python, "-B " + Quote(script), root, variables,
                    120000, null);
                result.Files.AddRange(files);
                if (run.ExitCode == 0 &&
                    run.Output.ToString().IndexOf("CUDA_OK", StringComparison.Ordinal) >= 0)
                {
                    result.Ready = true;
                    foreach (string file in files) result.Detail += Path.GetFileName(file) + " ";
                    result.Detail = "已加载 " + result.Detail.Trim();
                    return result;
                }
                result.Detail = Tail(run.AllText, 900);
                return result;
            }
            catch (Exception ex)
            {
                result.Detail = ex.Message;
                return result;
            }
            finally
            {
                try { if (File.Exists(script)) File.Delete(script); } catch { }
            }
        }

        // -----------------------------------------------------------------
        // State
        // -----------------------------------------------------------------
        private static void WriteState(string env, string requirements, string pythonVersion,
            string uvExe, CudaLoadResult cuda, string mode)
        {
            try
            {
                var lines = new List<string>();
                lines.Add("schema=1");
                lines.Add("arch=" + WindowsArchitecture.Label(WindowsArchitecture.CurrentOs).ToLowerInvariant());
                lines.Add("python=" + pythonVersion);
                lines.Add("uv=" + UvVersion);
                lines.Add("requirements_sha256=" + Hash(requirements));
                lines.Add("cuda_runtime=" + ActiveCudaRuntimeVersion);
                lines.Add("cublas=" + ActiveCublasVersion);
                lines.Add("mode=" + mode);
                lines.Add("verified=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                lines.Add("cuda_files=" + string.Join(";", cuda.Files.ToArray()));
                lines.Add("cuda_toolkit=" + (cuda.ReusedToolkit ? "local" : "wheel"));
                lines.Add("uv_exe=" + (uvExe ?? ""));
                Directory.CreateDirectory(env);
                File.WriteAllLines(Path.Combine(env, "state.ini"), lines.ToArray(),
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Warn(DiagnosticsArea.Environment, "安装 Basalt 环境",
                    "第 8 / 8 步 · 保存", "环境状态文件写入失败，但环境仍可使用", ex.Message);
            }
        }

        private static void WriteAdoptedState(string root, string python, string version,
            CudaLoadResult cuda)
        {
            try
            {
                string folder = RuntimeRoot(root);
                Directory.CreateDirectory(folder);
                var lines = new List<string>
                {
                    "schema=1",
                    "adopted=" + python,
                    "python=" + version,
                    "verified=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    "cuda_toolkit=" + (cuda.ReusedToolkit ? "local" : "wheel")
                };
                File.WriteAllLines(Path.Combine(folder, "adopted.ini"), lines.ToArray(),
                    new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        // -----------------------------------------------------------------
        // Process helpers
        // -----------------------------------------------------------------
        internal sealed class CommandResult
        {
            internal int ExitCode;
            internal bool TimedOut;
            internal readonly StringBuilder Output = new StringBuilder();
            internal readonly StringBuilder Errors = new StringBuilder();

            internal string AllText
            {
                get { return (Output.ToString() + Environment.NewLine + Errors).Trim(); }
            }
        }

        internal static CommandResult RunCommand(string exe, string args, string cwd,
            IDictionary<string, string> variables, int timeoutMilliseconds, Action<string> onLine,
            CancellationToken cancel = default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            var result = new CommandResult();
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            // Never inherit another interpreter's search path.
            try
            {
                psi.EnvironmentVariables.Remove("PYTHONHOME");
                psi.EnvironmentVariables.Remove("PYTHONPATH");
            }
            catch
            {
            }
            if (variables != null)
            {
                foreach (KeyValuePair<string, string> pair in variables)
                {
                    psi.EnvironmentVariables[pair.Key] = pair.Value;
                }
            }
            OfflineMode.ApplyChildProcessEnvironment(psi);

            var gate = new object();
            using (var process = new Process())
            {
                process.StartInfo = psi;
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (gate) result.Output.AppendLine(e.Data);
                    if (onLine != null)
                    {
                        try { onLine(e.Data); } catch { }
                    }
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (gate) result.Errors.AppendLine(e.Data);
                    if (onLine != null)
                    {
                        try { onLine(e.Data); } catch { }
                    }
                };
                EngineCapabilities.StartProbe(process);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                var clock = Stopwatch.StartNew();
                bool exited = process.WaitForExit(0);
                while (!exited && !cancel.IsCancellationRequested &&
                    clock.ElapsedMilliseconds < timeoutMilliseconds)
                {
                    int remaining = Math.Max(1, timeoutMilliseconds - (int)clock.ElapsedMilliseconds);
                    exited = process.WaitForExit(Math.Min(remaining, 100));
                }
                if (!exited)
                {
                    result.TimedOut = true;
                    try
                    {
                        using (var killer = Process.Start(new ProcessStartInfo(
                            Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                            "/F /T /PID " + process.Id)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }))
                        {
                            if (killer != null) killer.WaitForExit(5000);
                        }
                    }
                    catch
                    {
                    }
                    if (!process.WaitForExit(1000))
                    {
                        process.Kill();
                        process.WaitForExit();
                    }
                }
                else
                {
                    result.ExitCode = process.ExitCode;
                    lock (gate) result.Errors.Append(EngineCapabilities.LoaderError(result.ExitCode));
                    try
                    {
                        process.WaitForExit();
                    }
                    catch
                    {
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            return result;
        }

        internal static string Quote(string path)
        {
            return "\"" + path + "\"";
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length > 0) return lines[i].Trim();
            }
            return "";
        }

        internal static string Tail(string text, int length)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= length ? text : text.Substring(text.Length - length);
        }

        private static void EnsureWritable(string root)
        {
            try
            {
                Directory.CreateDirectory(root);
                string probe = Path.Combine(root, ".basalt-write-" + Guid.NewGuid().ToString("N"));
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }
                File.Delete(probe);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new SetupException(InstallFailureKind.Permission, SetupStage.Check,
                    "安装目录不可写：" + root, ex, ex.ToString(), null, 0, 0);
            }
            catch (IOException ex)
            {
                throw new SetupException(InstallFailureKind.DiskSpace, SetupStage.Check,
                    "安装目录无法写入：" + ex.Message, ex, ex.ToString(), null, 0, 0);
            }
        }

        private static bool IsTruthy(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string text = value.Trim();
            return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("on", StringComparison.OrdinalIgnoreCase);
        }

        private static void Step(Action<SetupProgressUpdate> progress, int step, string action,
            double? sub = null, string note = null, string component = null)
        {
            Emit(progress, step, action, component, sub, note, null, null, -1, -1, -1, false,
                false, false);
        }

        private static void Step(Action<SetupProgressUpdate> progress, int step, string action,
            double? sub, string note, string component, string source)
        {
            Emit(progress, step, action, component, sub, note, source, null, -1, -1, -1, false,
                false, false);
        }

        private static void Bytes(Action<SetupProgressUpdate> progress, int step, string action,
            string component, long received, long total, double speed, bool slow, string source)
        {
            Emit(progress, step, action, component, null, null, source, null, received, total,
                speed, slow, false, false);
        }

        private static void Waiting(Action<SetupProgressUpdate> progress, int step, string action,
            string waiting, string component)
        {
            Emit(progress, step, action, component, null, null, null, waiting, -1, -1, -1, false,
                false, false);
        }

        private static void Emit(Action<SetupProgressUpdate> progress, int step, string action,
            string component, double? sub, string note, string source, string waiting,
            long received, long total, double speed, bool slow, bool paused, bool failed)
        {
            if (progress == null) return;
            var update = new SetupProgressUpdate
            {
                Step = step,
                Action = action,
                Component = component,
                Received = received,
                Total = total,
                BytesPerSecond = speed,
                SubProgress = sub,
                Note = note,
                Source = source,
                Waiting = waiting,
                Slow = slow,
                Paused = paused,
                Failed = failed
            };
            try
            {
                progress(update);
            }
            catch
            {
            }
        }

        private static void DeleteDirectoryQuiet(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
            }
        }

        private static int HttpStatusFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            string[] codes = { "403", "404", "407", "429", "500", "502", "503", "504" };
            for (int i = 0; i < codes.Length; i++)
            {
                if (text.IndexOf("HTTP " + codes[i], StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf("status code: " + codes[i], StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf("(" + codes[i] + ")", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int value;
                    int.TryParse(codes[i], out value);
                    return value;
                }
            }
            return 0;
        }
    }
}
