using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using OpenVerse.Common;
using static OpenVerse.Launcher.Text;

namespace OpenVerse.Launcher;

sealed class PlayerError(string message) : Exception(message);

sealed class GameNotFound() : Exception;

sealed class GameSession(LauncherSettings settings, Action<string> status) : IDisposable
{
    readonly StreamWriter _log = OpenLog();
    bool _closed;
    Process? _server, _game;

    public int Port { get; private set; }

    public bool GameOpen => _game is { HasExited: false };

    public async Task Play(CancellationToken stop)
    {
        var game = FindGame();
        status(L("データを準備しています", "Preparing the data"));
        var ready = await Task.Run(() => GameData.Prepare(game, GameInstall.ClientData(), Layout.Data, Log), stop);
        if (!ready.CardMaster)
            throw new PlayerError(L("このPCのゲームにカードデータがありません．他のホストに一度参加すると取得できます．",
                                    "The game on this PC has no card data. Joining someone's host once gets it."));

        await StartServer(FreePort(HostAddress.DefaultPort), stop);
        await Run(game, $"127.0.0.1:{Port}", $"127.0.0.1:{Port}", stop);
    }

    public async Task Join(string address, CancellationToken stop)
    {
        var host = HostAddress.Read(address)
            ?? throw new PlayerError(L("ホストのアドレスを入力してください．", "Enter the host's address."));
        var game = FindGame();
        status(L("ホストに接続しています", "Reaching the host"));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new($"http://{host}/"), Timeout = TimeSpan.FromSeconds(10) };
        var decks = new DeckSync(new DeckStore(DeckStore.DefaultPath), http, PlayerId.Header);
        try
        {
            using var version = await http.GetAsync("openverse/version", stop);
            if (!version.IsSuccessStatusCode)
                throw new PlayerError(L("ホストのOpenVerseが古いバージョンです．0.5.0以降への更新が必要です．", "The host runs an old OpenVerse. It needs 0.5.0 or later."));
            Log($"host {host} runs {await version.Content.ReadAsStringAsync(stop)}, this is {BuildInfo.Version}");

            using var name = new HttpRequestMessage(HttpMethod.Post, "openverse/name") { Content = new StringContent(NameToUse() ?? "") };
            if (PlayerId.Header() is { } player) name.Headers.Add("UDID", player);
            await http.SendAsync(name, stop);
            await decks.Bring(stop);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested)
        {
            Log($"host {host}: {e.Message}");
            throw new PlayerError(L($"{host}に接続できません．アドレスと，ホストがOpenVerseを起動しているかを確認してください．",
                                    $"Can't reach {host}. Check the address and that the host has OpenVerse running."));
        }
        settings.Joined = host;
        settings.Save();

        // A PC that has the game's files serves its own. Another language's manifests would make the client delete them
        var assets = host;
        var client = GameInstall.ClientData();
        if (Directory.Exists(Path.Combine(client, "manifest")))
        {
            await StartServer(FreePort(HostAddress.DefaultPort + 1), stop, host);
            assets = $"127.0.0.1:{Port}";
        }

        using var saving = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var saver = KeepDecks(decks, saving.Token);
        try { await Run(game, host, assets, stop); }
        finally
        {
            saving.Cancel();
            await saver;
            // The host has often closed first, and then no answer comes at all
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await decks.TakeBack(patience.Token); }
            catch (Exception e) { Log($"decks: {e.Message}"); }
        }
    }

    // A session can end with a crash or a pulled plug, and the host can close before the player does
    async Task KeepDecks(DeckSync decks, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var state = "";
        for (var second = 1; ; second++)
        {
            try
            {
                await timer.WaitForNextTickAsync(stop);
                // The game has to see a deck right after it was saved in the deck builder
                if (second % 10 != 0 && decks.State == state) continue;
                state = decks.State;
                await decks.Exchange(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { Log($"decks: {e.Message}"); }
        }
    }

    public static IReadOnlyList<(string Name, string Address)> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !u.Address.ToString().StartsWith("169.254."))
                .Select(u => (n.Name, Address: u.Address.ToString(), Gateway: n.GetIPProperties().GatewayAddresses.Count > 0)))
            .OrderByDescending(x => x.Name.Contains("VPN", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                                    || x.Name.Contains("Hamachi", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Gateway)
            .Select(x => (x.Name, x.Address)).ToList();

    string? NameToUse() => settings.Name.Trim() is { Length: > 0 } name ? name : NameResolver.FromSteam();

    string FindGame() =>
        GameInstall.IsGame(settings.Game) ? settings.Game : GameInstall.Find() ?? throw new GameNotFound();

    static int FreePort(int from)
    {
        for (var port = from; port < from + 50; port++)
        {
            try
            {
                // Without this, a port that another program uses on 127.0.0.1 alone looks free
                using var probe = new TcpListener(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, port) { ExclusiveAddressUse = true };
                if (Socket.OSSupportsIPv6) probe.Server.DualMode = true;
                probe.Start();
                return port;
            }
            catch (SocketException) { }
        }
        throw new PlayerError(L($"{from}番以降のポートがすべて使用中です．", $"Every port from {from} on is taken."));
    }

    async Task StartServer(int port, CancellationToken stop, string? host = null)
    {
        Port = port;
        status(L("サーバーを起動しています", "Starting the server"));
        var psi = new ProcessStartInfo(Path.Combine(Layout.Program, "OpenVerse.Api.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Layout.Program,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["OPENVERSE_PORT"] = port.ToString();
        psi.Environment["OPENVERSE_DATA"] = Layout.Data;
        psi.Environment["OPENVERSE_NAME"] = NameToUse() ?? "";
        if (host is not null)
        {
            psi.Environment["OPENVERSE_ASSETS_ONLY"] = "1";
            psi.Environment["OPENVERSE_ASSET_FALLBACK"] = $"http://{host}";
        }
        var p = _server = Process.Start(psi) ?? throw new InvalidOperationException("the server did not start");
        Children.Add(p);
        void Line(string? line)
        {
            if (line is null) return;
            Log(line);
            if (line.StartsWith("Bundles: indexing", StringComparison.Ordinal))
                status(L("ゲームのファイルを確認しています (初回だけ1〜2分かかります)", "Looking through the game's files (a minute or two, the first time only)"));
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        while (true)
        {
            stop.ThrowIfCancellationRequested();
            if (p.HasExited) throw new PlayerError(L("サーバーを起動できませんでした．ログを確認してください．", "The server could not start. The log says why."));
            using var tcp = new TcpClient();
            try { await tcp.ConnectAsync(IPAddress.Loopback, port, stop); return; }
            catch (SocketException) { await Task.Delay(200, stop); }
        }
    }

    async Task Run(string game, string api, string assets, CancellationToken stop)
    {
        status(L("ゲームを準備しています", "Preparing the game"));
        string exe;
        try { exe = await Task.Run(() => ClientCopy.Prepare(game, Layout.Client, api, assets, stop), stop); }
        catch (InvalidDataException e)
        {
            Log(e.ToString());
            throw new PlayerError(L("このバージョンのゲームには対応していません．", "This build of the game isn't supported."));
        }
        catch (ArgumentException) { throw new PlayerError(L("ホストのアドレスが長すぎます．", "The host's address is too long.")); }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 0x70 or 0x27)  // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        {
            throw new PlayerError(L($"{Path.GetPathRoot(Layout.Client)}の空き容量が足りません．", $"Not enough free space on {Path.GetPathRoot(Layout.Client)}."));
        }
        catch (IOException e)
        {
            Log(e.ToString());
            throw new PlayerError(L("ゲームのファイルを準備できませんでした．ゲームが起動している場合は終了してください．", "Couldn't prepare the game's files. Close the game if it is still open."));
        }

        await WaitForSteam(stop);
        stop.ThrowIfCancellationRequested();
        status(L("ゲームを起動しています", "Starting the game"));
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        // Without these the game closes and has Steam open the original instead
        psi.Environment["SteamAppId"] = psi.Environment["SteamGameId"] = GameInstall.AppId;
        psi.Environment["UNITY_NOPROXY"] = $"localhost,127.0.0.1,{api.Split(':')[0]}";
        var started = DateTime.UtcNow;
        _game = Process.Start(psi) ?? throw new InvalidOperationException("the game did not start");
        Log($"game: {exe} (pid {_game.Id}) -> {api}, files from {assets}");
        Playing?.Invoke();
        try
        {
            var playing = Task.WhenAny(_game.WaitForExitAsync(stop), WindowClosed(_game.Id, stop)).Unwrap();
            // Somebody who joined plays on the host's server, and their own only hands out files
            var server = api == assets ? _server : null;
            if (server is not null) await Task.WhenAny(playing, server.WaitForExitAsync(stop));
            if (server is { HasExited: true } && !_game.HasExited)
            {
                Log($"server: ended with {server.ExitCode}");
                throw new PlayerError(L("サーバーが停止しました．ログを確認してください．", "The server stopped. The log says why."));
            }
            await playing;
            Log($"game: {(_game.HasExited ? $"closed with {_game.ExitCode}" : "its window closed")} after {(DateTime.UtcNow - started).TotalSeconds:F0} s");
        }
        catch (OperationCanceledException)
        {
            Log("game: stopped from the launcher");
            throw;
        }
        finally
        {
            status(L("終了しています", "Closing"));
            Ending?.Invoke();
            // The game takes seconds to go away, and the decks can come back meanwhile
            await Task.Run(() => End(_game));
        }
        // The client allows one copy of itself at a time and leaves without a word when there is another
        if (DateTime.UtcNow - started < TimeSpan.FromSeconds(8))
            throw new PlayerError(L("ゲームがすぐに終了しました．Steamにログインしていることと，他にShadowverseが起動していないことを確認してください．",
                                    "The game closed right away. Check that you are signed in to Steam and that no other Shadowverse is open."));
    }

    public event Action? Playing, Ending;

    // The process can stay behind when its window is gone, and nothing would ever end the session then
    static async Task WindowClosed(int pid, CancellationToken stop)
    {
        for (var (seen, without) = (false, 0); without < 3; await Task.Delay(1000, stop))
        {
            var open = HasWindow(pid);
            seen |= open;
            without = seen && !open ? without + 1 : 0;
        }
    }

    static bool HasWindow(int pid)
    {
        for (var h = IntPtr.Zero; (h = FindWindowExW(IntPtr.Zero, h, "UnityWndClass", null)) != IntPtr.Zero;)
            if (GetWindowThreadProcessId(h, out var owner) != 0 && owner == pid) return true;
        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string type, string? title);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);

    // The game needs a signed-in Steam, which takes a while longer than the process
    async Task WaitForSteam(CancellationToken stop)
    {
        const string key = @"HKEY_CURRENT_USER\Software\Valve\Steam";
        if (SignedIn()) return;
        var patience = 20;
        if (Process.GetProcessesByName("steam").Length == 0)
        {
            if (Registry.GetValue(key, "SteamExe", null) is not string exe || !File.Exists(exe)) return;
            Process.Start(new ProcessStartInfo(exe, "-silent") { UseShellExecute = true });
            patience = 60;
        }
        status(L("Steamのログインを待っています", "Waiting for Steam to sign in"));
        for (var i = 0; i < patience && !SignedIn(); i++) await Task.Delay(1000, stop);

        // After a crash the user stays in the registry, but with the id of a process that is gone
        static bool SignedIn() =>
            Registry.GetValue(key + @"\ActiveProcess", "ActiveUser", 0) is int and not 0
            && Registry.GetValue(key + @"\ActiveProcess", "pid", 0) is int pid && Process.GetProcessesByName("steam").Any(p => p.Id == pid);
    }

    static StreamWriter OpenLog()
    {
        Directory.CreateDirectory(Layout.Log);
        foreach (var old in new DirectoryInfo(Layout.Log).GetFiles("openverse_*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(29))
            try { old.Delete(); } catch (IOException) { }
        return new(Path.Combine(Layout.Log, $"openverse_{DateTime.Now:yyyyMMdd-HHmmss}.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
    }

    // The server's last lines can still arrive after everything is closed
    void Log(string line)
    {
        lock (_log) if (!_closed) _log.WriteLine(line.Length == 0 ? line : $"{DateTime.Now:HH:mm:ss.fff} {line}");
    }

    static void End(Process? p)
    {
        // not the whole tree, because a browser that the game opened belongs to it
        try { if (p is { HasExited: false }) p.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }

    public void Dispose()
    {
        // The next start needs the game's copy and the port to be free
        foreach (var p in new[] { _game, _server }) End(p);
        foreach (var p in new[] { _game, _server }) p?.WaitForExit(10_000);
        lock (_log)
        {
            _closed = true;
            _log.Dispose();
        }
    }
}
