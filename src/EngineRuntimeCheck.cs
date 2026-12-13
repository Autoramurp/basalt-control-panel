using System;
using System.Collections.Generic;
using System.IO;

namespace BasaltLauncher
{
    internal sealed class EngineLoadException : InvalidOperationException
    {
        internal EngineLoadException(string detail) : base("引擎加载失败：" + detail) { }
    }

    internal sealed class EngineRuntimeCheck : IDisposable
    {
        private readonly string root;
        private readonly string backup;
        private readonly string engineDirectory;
        private readonly List<string> moved = new List<string>();

        internal EngineRuntimeCheck(string root)
        {
            this.root = root;
            engineDirectory = Path.GetDirectoryName(RuntimeLayout.Engine(root));
            backup = Path.Combine(RuntimeEnvironment.RuntimeRoot(root), "dll-backups",
                Guid.NewGuid().ToString("N"));
        }

        internal static void Verify(string root, string python)
        {
            string exe = RuntimeLayout.Engine(root);
            if (!File.Exists(exe)) throw new FileNotFoundException("缺少 basalt.exe", exe);
            string version = BasaltUpdateChecker.ReadVersionFromExe(exe, root, python, true);
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException("引擎启动超时或未返回有效版本，请检查引擎文件。");
        }

        internal void Validate(string python, bool repair)
        {
            try { Verify(root, python); return; }
            catch (EngineLoadException)
            {
                if (!repair) throw;
            }

            // The caller has already loaded the replacement libraries in Python.
            // Only consider exact CUDA 13 filenames that shadow those libraries.
            foreach (string name in new[] { "cublas64_13.dll", "cublasLt64_13.dll", "cudart64_13.dll" })
            {
                string path = Path.Combine(engineDirectory, name);
                if (!File.Exists(path)) continue;
                Directory.CreateDirectory(backup);
                File.Move(path, Path.Combine(backup, name));
                moved.Add(name);
            }
            Verify(root, python);
            // Put back each library that does not reproduce the loader failure.
            foreach (string name in moved.ToArray())
            {
                string path = Path.Combine(engineDirectory, name);
                File.Move(Path.Combine(backup, name), path);
                moved.Remove(name);
                try { Verify(root, python); }
                catch (EngineLoadException)
                {
                    File.Move(path, Path.Combine(backup, name));
                    moved.Add(name);
                }
            }
            Verify(root, python);
        }

        internal void Commit()
        {
            if (moved.Count == 0) return;
            DiagnosticsLog.Info(DiagnosticsArea.Environment, "修复运行环境", "已备份冲突的 DLL",
                string.Join(", ", moved) + " → " + backup);
            moved.Clear();
        }

        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string name in moved)
            {
                try { File.Move(Path.Combine(backup, name), Path.Combine(engineDirectory, name)); }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0)
                throw new IOException("未能还原全部 DLL，备份位于 " + backup, new AggregateException(errors));
            try { Directory.Delete(backup, false); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
