using System.Runtime.InteropServices;

namespace OpenVerse.Common;

// AppMutex in the installer lists the same names
public static class SingleInstance
{
    public static IDisposable? Claim(string name, string title)
    {
        var mutex = new Mutex(true, name, out var first);
        if (first) return mutex;
        mutex.Dispose();
        if (FindWindowW(null, title) is var open && open != IntPtr.Zero)
        {
            ShowWindow(open, 9);  // SW_RESTORE
            SetForegroundWindow(open);
        }
        return null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? type, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
}
