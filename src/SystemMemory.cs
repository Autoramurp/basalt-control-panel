using System;
using System.Runtime.InteropServices;

namespace BasaltLauncher
{
    /// <summary>
    /// Real physical-memory readings from the OS, independent of the service.
    /// </summary>
    internal static class SystemMemory
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        internal static bool TryRead(out double totalMib, out double freeMib)
        {
            totalMib = 0;
            freeMib = 0;
            var status = new MemoryStatusEx();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            if (!GlobalMemoryStatusEx(ref status)) return false;
            totalMib = status.TotalPhys / (1024.0 * 1024.0);
            freeMib = status.AvailPhys / (1024.0 * 1024.0);
            return totalMib > 0;
        }

        internal static string FormatGiB(double mib)
        {
            return (mib / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        }
    }
}