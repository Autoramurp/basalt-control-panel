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
            double totalCommitMib;
            double availCommitMib;
            return TryReadDetailed(out totalMib, out freeMib,
                out totalCommitMib, out availCommitMib);
        }

        internal static bool TryReadDetailed(out double totalPhysMib, out double availPhysMib,
            out double totalCommitMib, out double availCommitMib)
        {
            totalPhysMib = 0;
            availPhysMib = 0;
            totalCommitMib = 0;
            availCommitMib = 0;
            var status = new MemoryStatusEx();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            if (!GlobalMemoryStatusEx(ref status)) return false;
            const double mib = 1024.0 * 1024.0;
            totalPhysMib = status.TotalPhys / mib;
            availPhysMib = status.AvailPhys / mib;
            totalCommitMib = status.TotalPageFile / mib;
            availCommitMib = status.AvailPageFile / mib;
            return totalPhysMib > 0;
        }

        internal static string Snapshot(out long freeRam, out long freeCommit)
        {
            freeRam = freeCommit = -1;
            var status = new MemoryStatusEx();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            if (!GlobalMemoryStatusEx(ref status)) return "内存采样失败 Win32=" + Marshal.GetLastWin32Error();
            freeRam = (long)(status.AvailPhys >> 20);
            freeCommit = (long)(status.AvailPageFile >> 20);
            return "可用/总物理内存=" + freeRam + "/" + (status.TotalPhys >> 20) +
                " MiB 提交余量/上限=" + freeCommit + "/" + (status.TotalPageFile >> 20) + " MiB";
        }

        internal static string FormatGiB(double mib)
        {
            return (mib / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        }
    }
}