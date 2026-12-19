using System.Runtime.InteropServices;

namespace OpenVerse.Engine;

public static class HostMemory
{
    // The pool takes null as no limit
    public static long? Available()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                // With a small page file the commit limit runs out while there is still RAM
                return GlobalMemoryStatusEx(ref m) ? (long)Math.Min(m.AvailPhys, m.AvailPageFile) : null;
            }
            if (OperatingSystem.IsLinux()) return ParseMemInfo(File.ReadLines("/proc/meminfo"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static long? ParseMemInfo(IEnumerable<string> lines)
    {
        var line = lines.FirstOrDefault(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal));
        return line?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var kb, ..] && long.TryParse(kb, out var n) ? n * 1024 : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
