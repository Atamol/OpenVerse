using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenVerse.Common;

// Content hash of the final card_master. A cache that hashes differently synced earlier and holds pre-patch cards
const string LatestHash = "0b82bbcc494650f0079f5142636b6d3fc8770e8cae5a52f08d2aaeea057d912f";

// Run before connecting the client to OpenVerse, which overwrites the card_master cache
CmdHelper.RegisterArg(Args.help, new CommandExplanation(
    "print this usage text", "help", "-h")
{ TakeValue = false });
CmdHelper.RegisterArg(Args.client, new CommandExplanation(
    "the Shadowverse client's data folder to read the card_master cache from; default: %UserProfile%\\AppData\\LocalLow\\Cygames\\Shadowverse", "client"));
CmdHelper.RegisterArg(Args.@out, new CommandExplanation(
    "where to write the extracted card_master and bundled data files; default: the folder next to this executable", "out"));
CmdHelper.RegisterArg(Args.game, new CommandExplanation(
    "the Shadowverse install folder to copy the engine assemblies from; default: found through Steam", "game"));

if (CmdHelper.HasFlag(args, Args.help))
{
    Console.WriteLine(CmdHelper.GenerateMan());
    return 0;
}

var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
var clientData = CmdHelper.ReadArg(args, Args.client)
    ?? Path.Combine(userProfile, "AppData", "LocalLow", "Cygames", "Shadowverse");
var outDir = CmdHelper.ReadArg(args, Args.@out) ?? Layout.InServer("data");

try { Console.OutputEncoding = Encoding.UTF8; } catch { }
Console.WriteLine($"client: {clientData}");
Console.WriteLine($"out:    {outDir}");
Directory.CreateDirectory(outDir);

var csv = ExtractCardMaster(clientData, outDir);
var extracted = csv is not null;
var latest = extracted && ContentHash(csv!) == LatestHash;
var engine = CopyEngine(CmdHelper.ReadArg(args, Args.game), Layout.Server);

string[] bundled = ["practice_info.json", "starter_decks.json", "deck_intro.json"];
var haveBundled = bundled.All(f => File.Exists(Path.Combine(outDir, f)));

Console.WriteLine();
Console.WriteLine(extracted ? "  [ok] card_master" : "  [--] card_master (not extracted)");
foreach (var f in bundled)
    Console.WriteLine(File.Exists(Path.Combine(outDir, f)) ? $"  [ok] {f}" : $"  [--] {f} (missing)");
Console.WriteLine(engine ? "  [ok] engine" : "  [--] engine (not set up)");
if (extracted && !latest)
    Console.WriteLine("  [!] card_master is not the final version");

var ready = extracted && haveBundled;
Console.WriteLine();

const uint MbError = 0x10, MbWarn = 0x30, MbInfo = 0x40;
var (title, ja, en, icon) =
    !ready ? ("セットアップ失敗 / Setup failed",
        "セットアップに失敗しました。コンソールの [--] を確認してください。",
        "Setup failed. Check the [--] lines in the console.", MbError)
    : !engine ? ("セットアップ完了 (警告) / Setup finished (warning)",
        "セットアップは完了しましたが、対戦エンジンを用意できませんでした。\n対人戦で同期ずれが起きやすくなります。コンソールの [--] engine を確認してください。",
        "Setup finished, but the battle engine could not be set up.\nPvP will desync more often. Check [--] engine in the console.", MbWarn)
    : !latest ? ("セットアップ完了 (警告) / Setup finished (warning)",
        "セットアップは完了しましたが、card_master が最新ではありません。\n終了直前まで同期していないクライアントのため、一部のカードが古い可能性があります。",
        "Setup finished, but your card_master is not the final version.\nYour client did not sync right before the end of service, so some cards may be outdated.", MbWarn)
    : ("セットアップ完了 / Setup complete",
        "セットアップが完了しました。openverse-launcher を実行して遊べます。",
        "Setup complete. Run openverse-launcher to play.", MbInfo);

Console.WriteLine(en.Replace("\n", " "));
if (!args.Contains("--quiet")) Notify(title, ja + "\n\n" + en, icon);
return ready ? 0 : 1;

static string? ExtractCardMaster(string clientData, string outDir)
{
    var outPath = Path.Combine(outDir, "card_master_full.csv.gz");
    var dir = Path.Combine(clientData, "cardmaster");
    // With Unlimited unlock on, the first master in the cache has no classes and only the second is the real one
    var found = (Directory.Exists(dir) ? Directory.GetFiles(dir, "card_master_*").Order() : Enumerable.Empty<string>())
        .Select(DecodeCache).OfType<string>().Where(HasClasses).ToList();
    var csv = found.FirstOrDefault(c => ContentHash(c) == LatestHash);
    if (csv is null && File.Exists(outPath) && ReadGz(outPath) is { } kept && ContentHash(kept) == LatestHash)
    {
        Console.WriteLine("card_master: the final version is already here, so it stays");
        return kept;
    }
    csv ??= found.FirstOrDefault();
    if (csv is null)
    {
        Console.Error.WriteLine($"card_master: nothing usable in {dir}");
        Console.Error.WriteLine("  Launch the logged-in client once, and run this before connecting to OpenVerse.");
        return null;
    }

    using (var fs = File.Create(outPath))
    using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        gz.Write(Encoding.UTF8.GetBytes(csv));

    Console.WriteLine($"card_master: {csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} rows -> {outPath}");
    return csv;
}

// UnityEngine.CoreModule stays the zip's stand-in, since the real one only fronts native calls that exist inside Unity
static bool CopyEngine(string? gameDir, string serverDir)
{
    var managed = gameDir is not null ? Path.Combine(gameDir, "Shadowverse_Data", "Managed") : FindManaged();
    if (managed is null || !Directory.Exists(managed))
    {
        Console.Error.WriteLine("engine: Shadowverse_Data\\Managed not found. Pass --game <install folder> if the game is not in a Steam library");
        return false;
    }

    Directory.CreateDirectory(serverDir);
    var copied = 0;
    foreach (var src in Directory.EnumerateFiles(managed, "*.dll"))
    {
        var name = Path.GetFileNameWithoutExtension(src);
        if (name == "UnityEngine.CoreModule" || !IsEngineAssembly(name)) continue;
        try { File.Copy(src, Path.Combine(serverDir, Path.GetFileName(src)), overwrite: true); copied++; }
        catch (IOException e) { Console.Error.WriteLine($"engine: could not copy {name} ({e.Message}). Close the servers and run this again"); }
    }
    Console.WriteLine($"engine: {copied} assemblies from {managed}");

    string[] needed = ["Assembly-CSharp.dll", "UnityEngine.CoreModule.dll", "OpenVerse.EngineHost.dll"];
    var missing = needed.Where(f => !File.Exists(Path.Combine(serverDir, f))).ToList();
    if (missing.Count > 0) Console.Error.WriteLine($"engine: missing {string.Join(", ", missing)}");
    return missing.Count == 0;
}

// Keep in step with EngineContext's allow-list, the only thing that loads these
static bool IsEngineAssembly(string n) =>
    n.StartsWith("UnityEngine", StringComparison.Ordinal) || n.StartsWith("Unity.", StringComparison.Ordinal)
    || n is "Assembly-CSharp" or "Assembly-CSharp-firstpass"
         or "CriMw.CriWare.Runtime" or "com.rlabrecque.steamworks.net" or "spine-unity" or "zxing.unity"
         or "Facebook.Unity" or "Facebook.Unity.Settings" or "P31RestKit" or "RedShellSDK" or "Ookii.Dialogs";

static string? FindManaged()
{
    var steams = new List<string>();
    if (OperatingSystem.IsWindows() &&
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string sp)
        steams.Add(sp);
    steams.Add(@"C:\Program Files (x86)\Steam");
    steams.Add(@"C:\Program Files\Steam");

    var libraries = new List<string>(steams);
    foreach (var steam in steams)
    {
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) continue;
        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
    }
    return libraries
        .Select(l => Path.Combine(l, "steamapps", "common", "Shadowverse", "Shadowverse_Data", "Managed"))
        .FirstOrDefault(Directory.Exists);
}

// The line layout differs across cache slots, so take the one that decrypts to the CSV
static string? DecodeCache(string path)
{
    foreach (var line in File.ReadAllLines(path).Where(l => l.Length > 0))
    {
        try
        {
            var d = WireCrypto.DecryptNode(line);
            if (d.Split('\n').Length > 100) return d;
        }
        catch { }
    }
    return null;
}

static bool HasClasses(string csv) =>
    csv.Split('\n').Any(l => l.Split(',', 9) is { Length: 9 } f && int.TryParse(f[7], out var clan) && clan > 0);

static string? ReadGz(string path)
{
    try
    {
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var sr = new StreamReader(gz);
        return sr.ReadToEnd();
    }
    catch (InvalidDataException) { return null; }
}

static string ContentHash(string csv)
{
    var rows = csv.Replace("\r", "").Split('\n').Where(l => l.Length > 0).OrderBy(l => l, StringComparer.Ordinal);
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows)))).ToLowerInvariant();
}

static void Notify(string title, string body, uint icon)
{
    if (OperatingSystem.IsWindows()) MessageBoxW(IntPtr.Zero, body, title, icon);
}

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

enum Args { help, client, @out, game }
