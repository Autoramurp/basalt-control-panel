using System;
using System.IO;
using System.Runtime.InteropServices;

namespace BasaltLauncher
{
    internal enum WindowsArchitectureKind
    {
        Unknown,
        X86,
        X64,
        Arm64
    }

    internal sealed class WindowsArchitectureSnapshot
    {
        internal WindowsArchitectureKind Os = WindowsArchitectureKind.Unknown;
        internal WindowsArchitectureKind Process = WindowsArchitectureKind.Unknown;
        internal WindowsArchitectureKind Package = WindowsArchitectureKind.Unknown;
        internal string Source = "unavailable";
    }

    /// <summary>
    /// Native Windows architecture detection. IsWow64Process2 is authoritative
    /// because it reports the native machine even when this process runs under
    /// emulation; GetNativeSystemInfo is the compatibility fallback. Bitness is
    /// never used as a substitute for architecture.
    /// </summary>
    internal static class WindowsArchitecture
    {
        internal const ushort ImageFileMachineI386 = 0x014c;
        internal const ushort ImageFileMachineAmd64 = 0x8664;
        internal const ushort ImageFileMachineArm64 = 0xaa64;
        internal const ushort ProcessorArchitectureIntel = 0;
        internal const ushort ProcessorArchitectureAmd64 = 9;
        internal const ushort ProcessorArchitectureArm64 = 12;
        internal const string PackageMarkerFile = "install-arch.txt";

        private static readonly object sync = new object();
        private static WindowsArchitectureSnapshot current;

        internal static WindowsArchitectureSnapshot Current
        {
            get
            {
                lock (sync)
                {
                    if (current == null)
                    {
                        string directory = "";
                        try
                        {
                            directory = Path.GetDirectoryName(
                                typeof(WindowsArchitecture).Assembly.Location);
                        }
                        catch
                        {
                        }
                        current = Detect(directory);
                    }
                    return current;
                }
            }
        }

        internal static WindowsArchitectureKind CurrentOs
        {
            get { return Current.Os; }
        }

        internal static WindowsArchitectureKind CurrentPackage
        {
            get { return Current.Package; }
        }

        internal static string Label(WindowsArchitectureKind architecture)
        {
            switch (architecture)
            {
                case WindowsArchitectureKind.X64: return "x64";
                case WindowsArchitectureKind.Arm64: return "ARM64";
                case WindowsArchitectureKind.X86: return "x86";
                default: return "未知";
            }
        }

        internal static string WindowsLabel(WindowsArchitectureKind architecture)
        {
            switch (architecture)
            {
                case WindowsArchitectureKind.X64: return "Windows x64";
                case WindowsArchitectureKind.Arm64: return "Windows ARM64";
                case WindowsArchitectureKind.X86: return "Windows x86";
                default: return "Windows（架构未知）";
            }
        }

        internal static WindowsArchitectureKind MapImageMachine(ushort machine)
        {
            switch (machine)
            {
                case ImageFileMachineAmd64: return WindowsArchitectureKind.X64;
                case ImageFileMachineArm64: return WindowsArchitectureKind.Arm64;
                case ImageFileMachineI386: return WindowsArchitectureKind.X86;
                default: return WindowsArchitectureKind.Unknown;
            }
        }

        internal static WindowsArchitectureKind MapProcessorArchitecture(ushort architecture)
        {
            switch (architecture)
            {
                case ProcessorArchitectureAmd64: return WindowsArchitectureKind.X64;
                case ProcessorArchitectureArm64: return WindowsArchitectureKind.Arm64;
                case ProcessorArchitectureIntel: return WindowsArchitectureKind.X86;
                default: return WindowsArchitectureKind.Unknown;
            }
        }

        /// <summary>
        /// Pure architecture resolution used by live probes and tests.
        /// IsWow64Process2's nativeMachine wins. A non-zero machine value it
        /// does not recognise remains Unknown instead of falling through to a
        /// guess. GetNativeSystemInfo is used only when the first probe is
        /// unavailable or returned zero.
        /// </summary>
        internal static WindowsArchitectureKind ResolveNativeArchitecture(
            bool wow64Available, ushort wow64NativeMachine,
            bool systemInfoAvailable, ushort systemInfoArchitecture)
        {
            if (wow64Available && wow64NativeMachine != 0)
            {
                return MapImageMachine(wow64NativeMachine);
            }
            if (systemInfoAvailable)
            {
                return MapProcessorArchitecture(systemInfoArchitecture);
            }
            return WindowsArchitectureKind.Unknown;
        }

        internal static WindowsArchitectureKind ResolveProcessArchitecture(
            bool wow64Available, ushort wow64ProcessMachine, ushort wow64NativeMachine,
            bool systemInfoAvailable, ushort systemInfoArchitecture, bool is64BitProcess)
        {
            if (wow64Available)
            {
                ushort machine = wow64ProcessMachine != 0
                    ? wow64ProcessMachine : wow64NativeMachine;
                if (machine == 0 && systemInfoAvailable)
                {
                    WindowsArchitectureKind native = MapProcessorArchitecture(systemInfoArchitecture);
                    if (native == WindowsArchitectureKind.X64)
                        return is64BitProcess
                            ? WindowsArchitectureKind.X64 : WindowsArchitectureKind.X86;
                    return WindowsArchitectureKind.Unknown;
                }
                return MapImageMachine(machine);
            }
            // Without IsWow64Process2 an x64 process under ARM64 emulation is
            // indistinguishable from a native ARM64 process. Only x64 Windows
            // has a safe bitness fallback; ARM64 stays Unknown rather than
            // being reported as AMD64 or native ARM64 incorrectly.
            if (systemInfoAvailable &&
                MapProcessorArchitecture(systemInfoArchitecture) == WindowsArchitectureKind.X64)
            {
                return is64BitProcess
                    ? WindowsArchitectureKind.X64 : WindowsArchitectureKind.X86;
            }
            return WindowsArchitectureKind.Unknown;
        }

        internal static WindowsArchitectureSnapshot Detect(string executableDirectory)
        {
            bool wow64Available = false;
            ushort processMachine = 0;
            ushort nativeMachine = 0;
            try
            {
                IntPtr handle = GetCurrentProcess();
                if (IsWow64Process2(handle, out processMachine, out nativeMachine))
                {
                    wow64Available = true;
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (DllNotFoundException)
            {
            }

            bool systemInfoAvailable = false;
            ushort systemInfoArch = 0;
            try
            {
                SYSTEM_INFO info;
                GetNativeSystemInfo(out info);
                systemInfoAvailable = true;
                systemInfoArch = info.ProcessorArchitecture;
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (DllNotFoundException)
            {
            }

            bool is64BitProcess;
            try
            {
                is64BitProcess = IntPtr.Size == 8;
            }
            catch
            {
                is64BitProcess = false;
            }

            WindowsArchitectureKind os = ResolveNativeArchitecture(
                wow64Available, nativeMachine, systemInfoAvailable, systemInfoArch);
            WindowsArchitectureKind process = ResolveProcessArchitecture(
                wow64Available, processMachine, nativeMachine,
                systemInfoAvailable, systemInfoArch, is64BitProcess);
            WindowsArchitectureSnapshot snapshot = new WindowsArchitectureSnapshot();
            snapshot.Os = os;
            snapshot.Process = process;
            snapshot.Source = wow64Available ? "IsWow64Process2" : "GetNativeSystemInfo";
            snapshot.Package = ReadPackageArchitecture(executableDirectory, process);
            return snapshot;
        }

        internal static WindowsArchitectureKind ReadPackageArchitecture(
            string executableDirectory, WindowsArchitectureKind fallbackProcess)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(executableDirectory))
                {
                    string marker = Path.Combine(executableDirectory, PackageMarkerFile);
                    if (File.Exists(marker))
                    {
                        string text = (File.ReadAllText(marker) ?? "").Trim().ToLowerInvariant();
                        if (text == "arm64" || text == "aarch64")
                            return WindowsArchitectureKind.Arm64;
                        if (text == "x64" || text == "amd64" || text == "x86_64")
                            return WindowsArchitectureKind.X64;
                    }
                }
            }
            catch
            {
            }
            // An old x64 installation has no marker. Its process architecture
            // is the package architecture; ARM64 processes are native ARM64.
            if (fallbackProcess == WindowsArchitectureKind.X64 ||
                fallbackProcess == WindowsArchitectureKind.Arm64)
            {
                return fallbackProcess;
            }
            return WindowsArchitectureKind.Unknown;
        }

        internal static WindowsArchitectureKind PeArchitecture(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    return PeArchitecture(stream);
                }
            }
            catch
            {
                return WindowsArchitectureKind.Unknown;
            }
        }

        internal static WindowsArchitectureKind PeArchitecture(byte[] bytes)
        {
            if (bytes == null) return WindowsArchitectureKind.Unknown;
            using (var stream = new MemoryStream(bytes, false))
            {
                return PeArchitecture(stream);
            }
        }

        internal static WindowsArchitectureKind PeArchitecture(Stream stream)
        {
            try
            {
                if (stream == null || !stream.CanSeek || !stream.CanRead) return WindowsArchitectureKind.Unknown;
                if (stream.Length < 64) return WindowsArchitectureKind.Unknown;
                stream.Position = 0;
                var dos = new byte[64];
                if (!ReadFully(stream, dos, 64)) return WindowsArchitectureKind.Unknown;
                if (dos[0] != 'M' || dos[1] != 'Z') return WindowsArchitectureKind.Unknown;
                int peOffset = BitConverter.ToInt32(dos, 0x3c);
                if (peOffset < 64 || peOffset > stream.Length - 6) return WindowsArchitectureKind.Unknown;
                stream.Position = peOffset;
                var header = new byte[6];
                if (!ReadFully(stream, header, 6)) return WindowsArchitectureKind.Unknown;
                if (header[0] != 'P' || header[1] != 'E' || header[2] != 0 || header[3] != 0)
                    return WindowsArchitectureKind.Unknown;
                ushort machine = BitConverter.ToUInt16(header, 4);
                return MapImageMachine(machine);
            }
            catch
            {
                return WindowsArchitectureKind.Unknown;
            }
        }

        internal static bool IsExpectedPe(string path, WindowsArchitectureKind expected)
        {
            if (expected != WindowsArchitectureKind.X64 && expected != WindowsArchitectureKind.Arm64)
                return false;
            return PeArchitecture(path) == expected;
        }

        private static bool ReadFully(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_INFO
        {
            public ushort ProcessorArchitecture;
            public ushort Reserved;
            public uint PageSize;
            public IntPtr MinimumApplicationAddress;
            public IntPtr MaximumApplicationAddress;
            public IntPtr ActiveProcessorMask;
            public uint NumberOfProcessors;
            public uint ProcessorType;
            public uint AllocationGranularity;
            public ushort ProcessorLevel;
            public ushort ProcessorRevision;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWow64Process2(IntPtr process,
            out ushort processMachine, out ushort nativeMachine);

        [DllImport("kernel32.dll")]
        private static extern void GetNativeSystemInfo(out SYSTEM_INFO systemInfo);
    }
}