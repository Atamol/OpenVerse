using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace OpenVerse.Decker.Internal;

public static class Theme
{
    private const int DwmUseDarkTitleBar = 20;

    private static ResourceDictionary? _colors;

    public static bool IsDark => AppConfig.Instance.Dark ?? Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static void Apply()
    {
        var before = _colors;
        _colors = new() { Source = new Uri($"Resources/Theme.{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        var all = Application.Current.Resources.MergedDictionaries;
        all.Add(_colors);
        all.Remove(before);

        foreach (Window window in Application.Current.Windows)
        {
            PaintTitleBar(window);
        }
    }

    public static void PaintTitleBar(Window window)
    {
        var dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).EnsureHandle(), DwmUseDarkTitleBar, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
