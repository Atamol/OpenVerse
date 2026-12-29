using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenVerse.Decker.Internal;

public static class TaskbarIcon
{
    private const int SetIcon = 0x80;

    private const int Big = 1;

    // WPF hands out a 32 px icon, which the taskbar would shrink to 24
    public static void Set(Window window)
    {
        var size = (int)Math.Round(24 * VisualTreeHelper.GetDpi(window).DpiScaleX);
        var icon = new IntPtr[1];
        if (PrivateExtractIcons(Environment.ProcessPath!, 0, size, size, icon, IntPtr.Zero, 1, 0) == 1)
        {
            SendMessage(new WindowInteropHelper(window).Handle, SetIcon, Big, icon[0]);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, IntPtr ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
