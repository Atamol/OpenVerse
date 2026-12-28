using System.Text;
using Microsoft.Win32;

namespace OpenVerse.Common;

// The client makes this id on its first start and sends it with every request, so it is what decks are kept under
public static class PlayerId
{
    const string Name = "UDID";
    // ObscuredPrefs leaves its default key in place in this client
    const string Key = "e806f6";

    public static string? Read() => Header() is { } h ? HeaderCodec.Decode(h) : null;

    public static string? Header()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var prefs = Registry.CurrentUser.OpenSubKey(@"Software\Cygames\Shadowverse");
        var saved = Convert.ToBase64String(Xor(Encoding.UTF8.GetBytes(Name), Key)) + "_h";
        return prefs?.GetValueNames().FirstOrDefault(n => n.StartsWith(saved, StringComparison.Ordinal)) is { } value
            && prefs.GetValue(value) is byte[] raw ? Decode(raw) : null;
    }

    public static string? Decode(byte[] raw)
    {
        try
        {
            var data = Convert.FromBase64String(Encoding.UTF8.GetString(raw).TrimEnd('\0'));
            // A type, a version, a device lock and a hash of 4 bytes follow the text
            return data.Length > 7 && Encoding.UTF8.GetString(Xor(data[..^7], Name + Key)) is { Length: > 0 } text ? text : null;
        }
        catch (FormatException) { return null; }
    }

    static byte[] Xor(byte[] bytes, string key) => [.. bytes.Select((b, i) => (byte)(b ^ key[i % key.Length]))];
}
