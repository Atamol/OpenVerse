using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using OpenVerse.Common;

namespace OpenVerse.Launcher;

enum Args { help, host, client, advertise }

static class Program
{
    const string Marker = "openverse";
    const string SteamAppId = "453480";
    const string CertPassword = "openverse";
    static readonly string[] RedirectHosts = ["utoongaize.shadowverse.jp", "shadowverse.akamaized.net"];

    static int Main(string[] args)
    {
        CmdHelper.RegisterArg(Args.help, new CommandExplanation(
            "print this usage text", "help", "-h")
        { TakeValue = false });
        CmdHelper.RegisterArg(Args.host, new CommandExplanation(
            "this decides whether running client or host. by default run in client mode and connects to the host ip or name. leave it out and join_host.txt beside the exe is read instead; empty there too means host mode", "host"));
        CmdHelper.RegisterArg(Args.client, new CommandExplanation(
            "the Shadowverse client's data folder (card_master cache, decks); default: %UserProfile%\\AppData\\LocalLow\\Cygames\\Shadowverse", "client"));
        CmdHelper.RegisterArg(Args.advertise, new CommandExplanation(
            "the IP advertised to joining clients for the battle server (host mode only); default: auto-detected LAN/VPN IP", "advertise"));

        if (CmdHelper.HasFlag(args, Args.help))
        {
            Console.WriteLine(CmdHelper.GenerateMan());
            return 0;
        }

        var baseDir = Layout.Root;
        var joinHost = CmdHelper.ReadArg(args, Args.host) ?? ReadHostFile(baseDir);

        if (!IsAdmin())
        {
            Console.WriteLine("elevating (hosts + cert need admin)...");
            return RelaunchAsAdmin(args) ? 0 : 1;
        }

        try
        {
            // A desync is usually noticed late, so every run keeps its log until build-release sees a new build
            var logDir = Layout.InRoot("openverse_log");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, $"openverse_{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var logStream = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            Console.WriteLine($"log: {logPath}");
            var tee = new TeeWriter(Console.Out, new StreamWriter(logStream, new UTF8Encoding(false)) { AutoFlush = true });
            Console.SetOut(tee);
            Console.SetError(tee);
        }
        catch { }

        return joinHost is not null ? RunJoin(baseDir, joinHost) : RunHost(baseDir, args);
    }

    sealed class TeeWriter(TextWriter a, TextWriter b) : TextWriter
    {
        public override Encoding Encoding => a.Encoding;
        public override void Write(char c) { a.Write(c); b.Write(c); }
        public override void Write(string? s) { a.Write(s); b.Write(s); }
        public override void WriteLine(string? s) { a.WriteLine(s); b.WriteLine(s); }
        public override void Flush() { a.Flush(); b.Flush(); }
    }

    // Decks live in the game's data folder, so replacing the OpenVerse folder with a new build never touches them
    static string GameDataDir(string[] args) =>
        CmdHelper.ReadArg(args, Args.client)
        ?? Environment.GetEnvironmentVariable("OPENVERSE_CLIENT_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "AppData", "LocalLow", "Cygames", "Shadowverse");

    static string ResolveDeckDb(string baseDir, string[] args)
    {
        var explicitPath = Environment.GetEnvironmentVariable("OPENVERSE_DECK_DB");
        if (explicitPath is not null) return explicitPath;

        var gameDir = GameDataDir(args);
        var target = Path.Combine(gameDir, "openverse.db");
        var legacy = Path.Combine(baseDir, "openverse.db");
        try
        {
            if (!Directory.Exists(gameDir)) Directory.CreateDirectory(gameDir);
            if (!File.Exists(target) && File.Exists(legacy))
            {
                File.Copy(legacy, target);
                Console.WriteLine($"moved your decks into the game folder: {target}");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"deck db: using the OpenVerse folder ({e.Message})");
            return legacy;
        }
        return target;
    }

    static int RunHost(string baseDir, string[] args)
    {
        // machine-wide, so an elevated run under another account finds it too and a new build leaves it alone
        var certPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenVerse", "openverse.pfx");

        var deckDb = ResolveDeckDb(baseDir, args);

        var cardMaster = Layout.InServer("data", "card_master_full.csv.gz");
        if (!File.Exists(cardMaster))
        {
            Console.Error.WriteLine($"card_master not found: {cardMaster}");
            Console.Error.WriteLine("Run openverse-setup first.");
            return 1;
        }

        var advertise = CmdHelper.ReadArg(args, Args.advertise) ?? DetectLanIp();

        Process? server = null, battle = null;
        var hostsEdited = false;
        X509Certificate2? cert = null;
        try
        {
            cert = CertGen.EnsureSelfSigned(certPath, CertPassword);
            InstallCert(cert);
            File.WriteAllBytes(Path.Combine(baseDir, "openverse.cer"), cert.Export(X509ContentType.Cert));  // for clients that cannot fetch it
            EditHosts();
            hostsEdited = true;
            var roomsKey = Guid.NewGuid().ToString("N");
            battle = StartBattle(baseDir, deckDb, roomsKey);
            server = StartServer(baseDir, advertise, certPath, deckDb, roomsKey);
            Console.WriteLine("server up on 80/443, battle on 3001.");
            Process.Start(new ProcessStartInfo($"steam://rungameid/{SteamAppId}") { UseShellExecute = true });
            Console.WriteLine("launched Shadowverse. close the game to stop.");
            WaitForGameExit();
        }
        finally
        {
            if (hostsEdited) RestoreHosts();
            if (cert != null) RemoveCert(cert);
            if (server is { HasExited: false }) server.Kill(entireProcessTree: true);
            if (battle is { HasExited: false }) battle.Kill(entireProcessTree: true);
            cert?.Dispose();
            Console.WriteLine("stopped. hosts restored.");
        }
        return 0;
    }

    static int RunJoin(string baseDir, string host)
    {
        X509Certificate2 cert;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            cert = X509CertificateLoader.LoadCertificate(http.GetByteArrayAsync($"http://{host}/openverse.cer").GetAwaiter().GetResult());
            Console.WriteLine($"got cert from {host}.");
        }
        catch (Exception e)
        {
            var local = Path.Combine(baseDir, "openverse.cer");  // offline fallback
            if (!File.Exists(local))
            {
                Console.Error.WriteLine($"could not fetch cert from host {host} ({e.Message}). is the host running and reachable (ping {host})?");
                return 1;
            }
            cert = X509CertificateLoader.LoadCertificateFromFile(local);
        }
        // The host cannot read this machine's username.txt or Steam install. Runs before the hosts redirect, while
        // {host} still resolves
        RegisterName(baseDir, host);
        PushDecks(baseDir, host);
        var hostsEdited = false;
        try
        {
            InstallCert(cert);
            EditHosts(host);
            hostsEdited = true;
            Console.WriteLine($"joined {host}. launching Shadowverse...");
            Process.Start(new ProcessStartInfo($"steam://rungameid/{SteamAppId}") { UseShellExecute = true });
            Console.WriteLine("close the game to stop.");
            WaitForGameExit();
            PullDecks(baseDir, host);
        }
        finally
        {
            if (hostsEdited) RestoreHosts();
            RemoveCert(cert);
            cert.Dispose();
            Console.WriteLine("stopped. hosts restored.");
        }
        return 0;
    }

    static string DeckFile(string baseDir) => Path.Combine(baseDir, "decks.json");

    static void PushDecks(string baseDir, string host)
    {
        var f = DeckFile(baseDir);
        if (!File.Exists(f)) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var json = File.ReadAllText(f);
            http.PostAsync($"http://{host}/openverse/decks", new StringContent(json)).GetAwaiter().GetResult();
            Console.WriteLine($"sent your decks to {host}.");
        }
        catch (Exception e) { Console.WriteLine($"could not send decks ({e.Message}); the host may not have them."); }
    }

    // hosts is still redirected at this point, so this takes the raw IP
    static void PullDecks(string baseDir, string host)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var json = http.GetStringAsync($"http://{host}/openverse/decks").GetAwaiter().GetResult();
            if (json.Trim() is "" or "[]") return;  // nothing to save, so keep the previous file
            File.WriteAllText(DeckFile(baseDir), json);
            Console.WriteLine("saved your decks locally.");
        }
        catch (Exception e) { Console.WriteLine($"could not save decks ({e.Message}); they stay on the host."); }
    }

    static void RegisterName(string baseDir, string host)
    {
        var name = NameResolver.Resolve(baseDir);
        if (name is null) { Console.WriteLine("no username.txt and no Steam persona found; the host will generate one."); return; }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.PostAsync($"http://{host}/openverse/name", new StringContent(name)).GetAwaiter().GetResult();
            Console.WriteLine($"registered name \"{name}\" with {host}.");
        }
        catch (Exception e) { Console.WriteLine($"could not register name with {host} ({e.Message}); the host will generate one."); }
    }

    // host.txt still works, or an install that has one would stop joining
    static string? ReadHostFile(string baseDir) =>
        ReadSetting(baseDir, "join_host.txt") ?? ReadSetting(baseDir, "host.txt");

    // Elevation goes through ShellExecute, which drops the environment, so an env var never reaches the elevated run
    static string? ReadSetting(string baseDir, string name)
    {
        var f = Path.Combine(baseDir, name);
        return File.Exists(f)
            ? File.ReadLines(f).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'))
            : null;
    }

    static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static bool RelaunchAsAdmin(string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args))
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        try { Process.Start(psi); return true; }
        catch { Console.Error.WriteLine("elevation cancelled."); return false; }
    }

    static void InstallCert(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (!store.Certificates.Contains(cert))
        {
            store.Add(cert);
            Console.WriteLine("cert trusted.");
        }
    }

    static void RemoveCert(X509Certificate2 cert)
    {
        try
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            if (store.Certificates.Contains(cert)) store.Remove(cert);
        }
        catch { }
    }

    static string HostsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    static string BackupPath => HostsPath + ".openverse.bak";

    static void EditHosts(string ip = "127.0.0.1")
    {
        var text = File.ReadAllText(HostsPath);
        if (!File.Exists(BackupPath)) File.Copy(HostsPath, BackupPath);
        File.WriteAllText(HostsPath, AddBlock(text, RedirectHosts, ip), new UTF8Encoding(false));
        Console.WriteLine($"hosts redirected to {ip}.");
    }

    static void RestoreHosts()
    {
        try
        {
            if (File.Exists(BackupPath))
            {
                File.Copy(BackupPath, HostsPath, overwrite: true);
                File.Delete(BackupPath);
            }
            else
            {
                File.WriteAllText(HostsPath, RemoveBlock(File.ReadAllText(HostsPath)), new UTF8Encoding(false));
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"hosts restore failed: {e.Message}"); }
    }

    static string AddBlock(string content, IEnumerable<string> hosts, string ip)
    {
        // Both names still have AAAA records, so with an IPv4-only entry a machine on IPv6 reaches the dead official
        // server. A joining machine only knows the host's v4, so v6 goes to a black hole (::)
        var v6 = ip == "127.0.0.1" ? "::1" : "::";
        var sb = new StringBuilder(RemoveBlock(content).TrimEnd('\r', '\n'));
        sb.Append('\n').Append($"# >>> {Marker} >>>\n");
        foreach (var h in hosts)
        {
            sb.Append(ip).Append(' ').Append(h).Append('\n');
            sb.Append(v6).Append(' ').Append(h).Append('\n');
        }
        sb.Append($"# <<< {Marker} <<<\n");
        return sb.ToString();
    }

    static string RemoveBlock(string content)
    {
        var start = $"# >>> {Marker} >>>";
        var end = $"# <<< {Marker} <<<";
        var kept = new List<string>();
        var skip = false;
        foreach (var l in content.Replace("\r\n", "\n").Split('\n'))
        {
            if (l.Trim() == start) { skip = true; continue; }
            if (l.Trim() == end) { skip = false; continue; }
            if (!skip) kept.Add(l);
        }
        return string.Join('\n', kept);
    }

    static string? DetectLanIp()
    {
        try
        {
            var addrs = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => new { n.Name, u.Address }))
                .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x.Address))
                .ToList();
            var pick = addrs.FirstOrDefault(x => x.Name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)) ?? addrs.FirstOrDefault();
            if (pick is null) return null;
            Console.WriteLine($"advertising {pick.Address} (auto-detected: {pick.Name})");
            return pick.Address.ToString();
        }
        catch { return null; }
    }

    static Process StartServer(string baseDir, string? advertise, string certPath, string deckDb, string roomsKey)
    {
        var overridePath = Environment.GetEnvironmentVariable("OPENVERSE_SERVER");
        var exe = Layout.InServer("OpenVerse.Api.exe");
        ProcessStartInfo psi;
        if (overridePath is { } o)  // dev only
            psi = o.EndsWith(".dll") ? new ProcessStartInfo("dotnet", $"\"{o}\"") : new ProcessStartInfo(o);
        else if (File.Exists(exe))
            psi = new ProcessStartInfo(exe);
        else
            throw new FileNotFoundException(
                $"OpenVerse.Api.exe not found next to the launcher ({baseDir}). Run from the full release folder.");
        psi.Environment["OPENVERSE_LISTEN"] = "1";
        psi.Environment["OPENVERSE_CERT"] = certPath;
        psi.Environment["OPENVERSE_DECK_DB"] = deckDb;
        psi.Environment["OPENVERSE_ROOMS_URL"] = "http://127.0.0.1:3001/rooms";
        psi.Environment["OPENVERSE_ROOMS_KEY"] = roomsKey;
        if (advertise is not null) psi.Environment["OPENVERSE_NODE_URL"] = $"{advertise}:3001";
        psi.UseShellExecute = false;
        psi.WorkingDirectory = Layout.Server;
        return StartWithTee(psi);
    }

    static Process StartBattle(string baseDir, string deckDb, string roomsKey)
    {
        var exe = Layout.InServer("OpenVerse.Battle.exe");
        if (!File.Exists(exe))
            throw new FileNotFoundException(
                $"OpenVerse.Battle.exe not found next to the launcher ({baseDir}). Run from the full release folder.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Layout.Server };
        psi.Environment["ASPNETCORE_URLS"] = "http://0.0.0.0:3001";
        psi.Environment["OPENVERSE_DECK_DB"] = deckDb;
        psi.Environment["OPENVERSE_ROOMS_KEY"] = roomsKey;
        // engine.txt ships with the build, so it sits with the servers and not beside join_host.txt
        if (ReadSetting(Layout.Server, "engine.txt") is { } role)
        {
            psi.Environment["OPENVERSE_ENGINE_ROLE"] = role;
            Console.WriteLine($"engine role: {role} (from engine.txt)");
        }
        // engine.txt only names a role, so a host that never ran setup still reports one while nothing answers
        if (!File.Exists(Layout.InServer("Assembly-CSharp.dll")))
            Console.WriteLine("engine: not set up, so matches with other players will fall out of sync. Run openverse-setup first");
        return StartWithTee(psi);
    }

    static Process StartWithTee(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        var p = Process.Start(psi) ?? throw new InvalidOperationException("start failed");
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    static void WaitForGameExit()
    {
        for (var i = 0; i < 30; i++)
        {
            var p = Process.GetProcessesByName("Shadowverse").FirstOrDefault();
            if (p != null) { p.WaitForExit(); return; }
            Thread.Sleep(1000);
        }
        Console.WriteLine("(game not detected. press Enter to stop)");
        Console.ReadLine();
    }
}
