using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BasaltLauncher
{
    /// <summary>
    /// Windows Job Object configured with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
    /// Used exclusively for engine processes running behind the console's
    /// on-demand proxy on an internal loopback port so a console crash or
    /// forced termination never leaves an unreachable process holding VRAM.
    /// Direct-mode engines are intentionally NOT assigned so closing the
    /// console keeps direct models alive as before.
    /// </summary>
    internal sealed class EngineProcessJob : IDisposable
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;
        private const uint JobObjectLimitBreakawayOk = 0x00000800;

        private readonly object sync = new object();
        private IntPtr handle;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob,
            int infoType,
            IntPtr lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        internal bool IsValid
        {
            get
            {
                lock (sync)
                {
                    return handle != IntPtr.Zero;
                }
            }
        }

        internal EngineProcessJob()
        {
            IntPtr created = CreateJobObject(IntPtr.Zero, null);
            if (created == IntPtr.Zero) return;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitBreakawayOk;
            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!SetInformationJobObject(created, JobObjectExtendedLimitInformation, buffer, (uint)length))
                {
                    CloseHandle(created);
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            handle = created;
        }

        internal bool Assign(Process process)
        {
            if (process == null) return false;
            lock (sync)
            {
                if (handle == IntPtr.Zero) return false;
                try
                {
                    if (process.HasExited) return false;
                    return AssignProcessToJobObject(handle, process.Handle);
                }
                catch
                {
                    return false;
                }
            }
        }

        public void Dispose()
        {
            IntPtr toClose;
            lock (sync)
            {
                toClose = handle;
                handle = IntPtr.Zero;
            }
            if (toClose != IntPtr.Zero)
            {
                try { CloseHandle(toClose); } catch { }
            }
        }
    }
}
