using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OpenVerse.Launcher;

// 0.4.0 and earlier edited the hosts file and trusted a certificate machine-wide, and left both behind when closed early
static class OldSetup
{
    const string Begin = "# >>> openverse >>>", End = "# <<< openverse <<<";

    static string Hosts => Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
    static string Pfx => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenVerse", "openverse.pfx");

    public static bool Left()
    {
        try { return (File.Exists(Hosts) && File.ReadAllText(Hosts).Contains(Begin)) || Certificates(OpenFlags.ReadOnly, _ => { }) > 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static async Task<bool> RemoveAsAdmin()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--cleanup") { UseShellExecute = true, Verb = "runas" });
            if (p is null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // The player declined the admin prompt
    }

    public static int Remove()
    {
        try
        {
            // People write comments in the hosts file in all kinds of code pages, and Latin1 keeps every byte as it is
            if (File.Exists(Hosts) && Encoding.Latin1.GetString(File.ReadAllBytes(Hosts)) is var text && text.Contains(Begin))
                File.WriteAllBytes(Hosts, Encoding.Latin1.GetBytes(WithoutBlock(text)));
            File.Delete(Hosts + ".openverse.bak");
            if (File.Exists(Pfx)) File.Delete(Pfx);
            Certificates(OpenFlags.ReadWrite, null);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { return 1; }
    }

    // The end mark can be missing, so only lines that name the game are dropped
    public static string WithoutBlock(string hosts)
    {
        var kept = new List<string>();
        var inside = false;
        foreach (var line in hosts.Split('\n'))
        {
            var text = line.Trim();
            if (text is Begin or End) inside = text == Begin;
            else if (!inside || !text.Contains("shadowverse")) kept.Add(line);
        }
        return string.Join('\n', kept);
    }

    static int Certificates(OpenFlags access, Action<X509Certificate2>? seen)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(access);
        var found = store.Certificates.Where(c => c.Subject == "CN=OpenVerse" && c.Issuer == c.Subject).ToList();
        foreach (var c in found)
            if (seen is not null) seen(c);
            else store.Remove(c);
        return found.Count;
    }
}
