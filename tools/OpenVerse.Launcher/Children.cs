using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenVerse.Launcher;

// Windows closes everything in the job with this process, so a killed launcher leaves no server behind
static class Children
{
    static readonly IntPtr Job = Create();

    public static void Add(Process p) => AssignProcessToJobObject(Job, p.Handle);

    static IntPtr Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var info = new Limits { Flags = 0x2000 };  // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<Limits>());
        return job;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, of which only the flags matter here
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr security, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
