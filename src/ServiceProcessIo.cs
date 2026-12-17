using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BasaltLauncher
{
    /// <summary>
    /// Reads cumulative I/O counters for the service process and its children
    /// (cmd -> python -> engine). The watchdog uses read-transfer growth as real
    /// loading progress. Counters are only taken from this process tree, never
    /// from unrelated system processes.
    /// </summary>
    internal static class ServiceProcessIo
    {
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(IntPtr process, out IO_COUNTERS counters);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        internal static long? TryReadTreeReadBytes(int rootPid)
        {
            if (rootPid <= 0) return null;
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            IntPtr snapshot = IntPtr.Zero;
            try
            {
                snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snapshot == INVALID_HANDLE_VALUE || snapshot == IntPtr.Zero) return null;
                var children = new Dictionary<int, List<int>>();
                var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                if (Process32First(snapshot, ref entry))
                {
                    do
                    {
                        int pid = unchecked((int)entry.th32ProcessID);
                        int parent = unchecked((int)entry.th32ParentProcessID);
                        if (pid > 0 && parent > 0 && pid != parent)
                        {
                            List<int> list;
                            if (!children.TryGetValue(parent, out list))
                            {
                                list = new List<int>();
                                children[parent] = list;
                            }
                            if (!list.Contains(pid)) list.Add(pid);
                        }
                    } while (Process32Next(snapshot, ref entry));
                }

                var queue = new Queue<int>();
                var visited = new HashSet<int>();
                queue.Enqueue(rootPid);
                visited.Add(rootPid);
                long total = 0;
                bool any = false;
                while (queue.Count > 0)
                {
                    int pid = queue.Dequeue();
                    IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                    if (handle != IntPtr.Zero)
                    {
                        try
                        {
                            IO_COUNTERS counters;
                            if (GetProcessIoCounters(handle, out counters))
                            {
                                any = true;
                                total += (long)counters.ReadTransferCount;
                            }
                        }
                        finally
                        {
                            CloseHandle(handle);
                        }
                    }
                    List<int> kids;
                    if (children.TryGetValue(pid, out kids))
                    {
                        foreach (int kid in kids)
                        {
                            if (visited.Add(kid)) queue.Enqueue(kid);
                        }
                    }
                }
                return any ? total : (long?)null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (snapshot != IntPtr.Zero && snapshot != INVALID_HANDLE_VALUE) CloseHandle(snapshot);
            }
        }
    }
}