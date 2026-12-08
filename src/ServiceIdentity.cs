using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace BasaltLauncher
{
    internal static class ServiceIdentity
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        internal static bool Matches(Process process, string root)
        {
            using (var info = new ManagementObject("Win32_Process.Handle='" + process.Id + "'"))
            {
                info.Get();
                string image = Path.GetFileNameWithoutExtension(Convert.ToString(info["ExecutablePath"]));
                if (!string.Equals(image, "python", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(image, "pythonw", StringComparison.OrdinalIgnoreCase)) return false;
                string line = Convert.ToString(info["CommandLine"]);
                if (string.IsNullOrWhiteSpace(line)) return false;
                int count;
                IntPtr argv = CommandLineToArgvW(line, out count);
                if (argv == IntPtr.Zero) return false;
                try
                {
                    bool server = false, engine = false;
                    string expected = Path.GetFullPath(Path.Combine(root, "bin", "basalt.exe"));
                    string previous = "";
                    for (int i = 0; i < count; i++)
                    {
                        string word = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                        if (previous == "-m" && word == "serve.server") server = true;
                        if (previous == "--engine-bin" && Path.IsPathRooted(word))
                            engine = string.Equals(Path.GetFullPath(word), expected, StringComparison.OrdinalIgnoreCase);
                        previous = word;
                    }
                    return server && engine && !process.HasExited;
                }
                finally { LocalFree(argv); }
            }
        }
    }
}
