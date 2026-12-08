using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace BasaltLauncher
{
    internal static class RuntimeEnvironment
    {
        private const string Wheel = "https://files.pythonhosted.org/packages/11/0b/50e13ebc1eedb36d88524b7740f78351be33213073e3faf81ac8925d0c6e/uv-0.9.18-py3-none-win_amd64.whl";
        private const string WheelHash = "c82b0e2e36b33e2146fba5f0ae6906b9679b3b5fe6a712e5d624e45e441e58e9";

        internal static string Hash(string path)
        {
            using (var input = File.OpenRead(path))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        private static string Managed(string root, string requirements)
        {
            return Path.Combine(root, ".basalt-runtime", "v1-" + Hash(requirements).Substring(0, 16));
        }

        internal static string Python(string root)
        {
            string requirements = Path.Combine(root, "requirements.txt");
            if (File.Exists(requirements))
            {
                try
                {
                    string managed = Managed(root, requirements);
                    string managedPython = Path.Combine(managed, "Scripts", "python.exe");
                    if (File.Exists(Path.Combine(managed, "ready")) && File.Exists(managedPython))
                        return managedPython;
                }
                catch
                {
                    // Unreadable requirements or a locked runtime folder should
                    // fall back to the plainly visible .venv, not crash the UI.
                }
            }
            string venv = Path.Combine(root, ".venv", "Scripts", "python.exe");
            if (File.Exists(venv)) return venv;
            return null;
        }

        internal static string EnsureModelsFolder(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }
            string lower = Path.Combine(root, "models");
            string upper = Path.Combine(root, "Models");
            try
            {
                if (Directory.Exists(upper))
                {
                    return upper;
                }
                if (!Directory.Exists(lower))
                {
                    Directory.CreateDirectory(lower);
                }
                return lower;
            }
            catch
            {
                return lower;
            }
        }

        internal static void SetLibraryPath(ProcessStartInfo psi, string python)
        {
            if (string.IsNullOrWhiteSpace(python)) return;
            string env = Path.GetDirectoryName(Path.GetDirectoryName(python));
            string libs = Path.Combine(env, "Lib", "site-packages", "nvidia");
            if (!Directory.Exists(libs)) return;
            var dirs = Directory.GetFiles(libs, "*.dll", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase);
            string existing = psi.EnvironmentVariables["PATH"] ?? "";
            psi.EnvironmentVariables["PATH"] = string.Join(";", dirs) +
                (existing.Length == 0 ? "" : ";" + existing);
        }

        internal static string Prepare(string root, string package, Action<string> progress)
        {
            if (!Environment.Is64BitOperatingSystem)
                throw new InvalidOperationException("需要 Windows x64。");
            EnsureVisualCpp(progress);
            string req = Path.Combine(package, "requirements.txt");
            if (!File.Exists(req))
                throw new InvalidOperationException(
                    "运行目录缺少 requirements.txt，无法创建 Python 环境。请重新解压官方 ZIP。");
            string env = Managed(root, req);
            string python = Path.Combine(env, "Scripts", "python.exe");
            string marker = Path.Combine(env, "ready");
            string home = Path.GetDirectoryName(env);
            Directory.CreateDirectory(home);
            using (var gate = new FileStream(Path.Combine(home, "install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                if (File.Exists(marker) && File.Exists(python))
                {
                    try
                    {
                        Probe(python, package);
                        EnsureModelsFolder(root);
                        return python;
                    }
                    catch
                    {
                        try { File.Delete(marker); } catch { }
                    }
                }
                if (progress != null) progress("正在安装独立 Python、CUDA 运行库和服务依赖…");
                string temp = Path.Combine(Path.GetTempPath(), "basalt-python-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                try
                {
                    string zip = Path.Combine(temp, "uv.zip");
                    using (var client = new WebClient()) client.DownloadFile(Wheel, zip);
                    if (Hash(zip) != WheelHash) throw new InvalidDataException("安装工具校验失败。");
                    string unpack = Path.Combine(temp, "tool");
                    ZipFile.ExtractToDirectory(zip, unpack);
                    string uv = Directory.GetFiles(unpack, "uv.exe", SearchOption.AllDirectories).Single();
                    if (!File.Exists(python))
                        Run(uv, "venv --no-config --managed-python --python 3.13 " + Quote(env), home, home,
                            20 * 60 * 1000);
                    Run(uv, "pip install --no-config --index-url https://pypi.org/simple --python " + Quote(python) +
                        " -r " + Quote(req) + " nvidia-cuda-runtime==13.0.96 nvidia-cublas==13.0.2.14", home, home,
                        90 * 60 * 1000);
                    Probe(python, package);
                    File.WriteAllText(marker, "1");
                }
                finally { try { Directory.Delete(temp, true); } catch (IOException) {} }
            }
            EnsureModelsFolder(root);
            return python;
        }

        private static void EnsureVisualCpp(Action<string> progress)
        {
            using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = registry.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64"))
            {
                if (key != null && Equals(key.GetValue("Installed"), 1) &&
                    Convert.ToInt32(key.GetValue("Minor", 0)) >= 44) return;
            }
            if (progress != null) progress("正在安装 Microsoft Visual C++ x64 运行库…");
            string temp = Path.Combine(Path.GetTempPath(), "basalt-vc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string installer = Path.Combine(temp, "vc_redist.x64.exe");
            try
            {
                using (var client = new WebClient())
                    client.DownloadFile("https://aka.ms/vs/17/release/vc_redist.x64.exe", installer);
                var check = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                    @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -NonInteractive -Command \"$s=Get-AuthenticodeSignature -LiteralPath $env:BASALT_VC_INSTALLER; " +
                    "if ($s.Status -ne 'Valid' -or $s.SignerCertificate.GetNameInfo('SimpleName',$false) -ne 'Microsoft Corporation'){exit 1}\"");
                check.UseShellExecute = false;
                check.CreateNoWindow = true;
                check.EnvironmentVariables["BASALT_VC_INSTALLER"] = installer;
                using (var verifier = Process.Start(check))
                {
                    if (!verifier.WaitForExit(60000))
                    {
                        try { verifier.Kill(); } catch { }
                        throw new TimeoutException("Microsoft 安装包签名验证超时。");
                    }
                    if (verifier.ExitCode != 0) throw new InvalidDataException("Microsoft 安装包签名验证失败。");
                }
                using (var setup = Process.Start(new ProcessStartInfo(installer, "/install /passive /norestart")
                    { UseShellExecute = true }))
                {
                    if (!setup.WaitForExit(15 * 60 * 1000))
                    {
                        try { setup.Kill(); } catch { }
                        throw new TimeoutException("Microsoft 运行库安装超时，请手动安装后重试。");
                    }
                    if (setup.ExitCode == 3010)
                        throw new InvalidOperationException("Microsoft 运行库已安装，请重启 Windows 后再次打开配置向导。");
                    if (setup.ExitCode != 0) throw new InvalidOperationException("Microsoft 运行库安装失败：" + setup.ExitCode);
                }
            }
            finally { try { Directory.Delete(temp, true); } catch (IOException) {} }
        }

        private static void Probe(string python, string package)
        {
            Run(python, "-B -c \"import jinja2, numpy, PIL, pypdf, psutil, regex, yaml, serve.server\"",
                package, null, 5 * 60 * 1000);
        }

        internal static string Quote(string path) { return "\"" + path + "\""; }

        private static void Run(string exe, string args, string cwd, string home,
            int timeoutMilliseconds = 30 * 60 * 1000)
        {
            var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (home != null)
            {
                psi.EnvironmentVariables["UV_PYTHON_INSTALL_DIR"] = Path.Combine(home, "python");
                psi.EnvironmentVariables["UV_CACHE_DIR"] = Path.Combine(home, "cache");
            }
            else SetLibraryPath(psi, exe);
            using (var process = Process.Start(psi))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMilliseconds))
                {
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
                        try { process.Kill(); } catch { }
                    }
                    throw new TimeoutException(Path.GetFileName(exe) + " 超过 " +
                        (timeoutMilliseconds / 60000) + " 分钟没有完成，已终止。请检查网络后重试。");
                }
                Task.WaitAll(output, errors);
                if (process.ExitCode != 0)
                {
                    string message = errors.Result.Trim();
                    throw new InvalidOperationException(Path.GetFileName(exe) + ": " +
                        (message.Length > 1500 ? message.Substring(message.Length - 1500) : message));
                }
            }
        }
    }
}
