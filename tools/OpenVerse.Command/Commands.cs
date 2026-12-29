using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Command;

public sealed class Commands(Machine on)
{
    const string Unit = "openverse", Package = "openverse_amd64.deb";
    // EX_CONFIG, the server's exit code when it has no card data
    const string NoData = "78";

    readonly Settings _settings = new(on.Settings);
    bool _yes;

    static string L(string ja, string en) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? ja : en;

    public async Task<int> Run(params string[] args)
    {
        if (args is ["log", .. var options])
            return on.Run("journalctl", ["-u", Unit, .. options is [] ? ["-n", "100", "--no-pager"] : options]);

        _yes = args.Any(IsYes);
        string[] words = [.. args.Where(a => !IsYes(a))];
        switch (words)
        {
            case [] or ["help" or "--help" or "-h", ..]: on.Say(Help()); return 0;
            case ["version" or "--version"]: on.Say(BuildInfo.Version); return 0;
            case ["status"]: return await Status();
            case ["config"]: return List();
            case ["config", var name]: return Show(name);
            case ["start" or "stop" or "restart" or "update"] or ["update" or "import", _] or ["config", _, _]: break;
            default: on.Complain(Help()); return 2;
        }
        if (!on.Root) return Fail(L($"管理者権限が必要です: sudo openverse {string.Join(' ', args)}", $"This needs root: sudo openverse {string.Join(' ', args)}"));
        return words switch
        {
            ["start"] => await Start(),
            ["stop"] => await Stop(),
            ["restart"] => await MayCutOff() ? await Start("restart") : 1,
            ["config", var name, var value] => await Change(name, value),
            ["import", var folder] => await Import(folder),
            ["update", var file] => await Install(file),
            _ => await Update(),
        };
    }

    static bool IsYes(string arg) => arg is "-y" or "--yes";

    int Fail(string why) { on.Complain(why); return 1; }

    static string Help() => L("""
        使い方: openverse <コマンド>

          status              サーバーの状態を表示する
          start               サーバーを起動する (マシンの起動時にも自動で起動する)
          stop                サーバーを停止する (次にstartするまで起動しない)
          restart             サーバーを再起動する
          log [-f]            ログの末尾を表示する (-fで以降のログも表示する)
          config              設定の一覧を表示する
          config NAME VALUE   設定を変更する (VALUEをdefaultにするとデフォルト値に戻る)
          update [FILE]       最新版に更新する (FILEを指定すると，そのdebをインストールする)
          import FOLDER       Windowsで生成したデータを取り込む
          version             バージョンを表示する

        設定の変更と，start，stop，restart，log，update，importには，sudoが必要です．
        使用中のルームがある場合は，サーバーの停止前に確認します (-yを付けると確認しません)．
        """, """
        Usage: openverse <command>

          status              show how the server is doing
          start               start the server, now and whenever the machine boots
          stop                stop the server until the next start
          restart             restart the server
          log [-f]            show the end of the log (-f keeps going)
          config              list the settings
          config NAME VALUE   change a setting (the value "default" resets it)
          update [FILE]       install the newest version, or the deb you name
          import FOLDER       take in the card data made on Windows
          version             show the version

        Changing a setting and start, stop, restart, log, update and import need sudo.
        When rooms are in use, it asks before stopping the server. -y skips the question.
        """);

    int Port => int.TryParse(_settings.Get(Settings.All[0]), out var port) ? port : HostAddress.DefaultPort;

    string State => on.Read("systemctl", "show", Unit, "-p", "ActiveState", "--value");
    bool Active => State is not ("inactive" or "failed");
    // openverse stop also clears a failure, so a failed server was meant to be running
    bool Wanted => State != "inactive";

    async Task<int> Status()
    {
        if (State != "inactive") return Describe(await Answer(on.Glance));
        on.Say($"OpenVerse {BuildInfo.Version}");
        on.Say(L("状態: 停止中", "State: stopped"));
        return 1;
    }

    int Describe(ServerStatus? answer)
    {
        on.Say($"OpenVerse {BuildInfo.Version}");
        if (answer is not { } server) return NoAnswer();
        on.Say(L($"状態: 稼働中 ({server.Started.ToLocalTime():MM-dd HH:mm}から)", $"State: running since {server.Started.ToLocalTime():MM-dd HH:mm}"));
        on.Say(L("アドレス: ", "Address: ") + string.Join(", ", Addresses().Select(a => Port == HostAddress.DefaultPort ? a : $"{a}:{Port}")));
        on.Say(L($"使用中のルーム: {server.Rooms}", $"Rooms in use: {server.Rooms}") + (server.MaxRooms is { } max ? L($" (最大{max})", $" (up to {max})") : ""));
        on.Say(L("メモリ: ", "Memory: ") + $"{server.Memory >> 20} MB");
        if (!server.Engine) on.Say(L("バトルエンジン: 停止中 (理由はログのEngineの行を参照)", "Battle engine: off (the Engine line in the log says why)"));
        return 0;
    }

    static IEnumerable<string> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && !new[] { "docker", "br-", "veth", "virbr" }.Any(n.Name.StartsWith))
            .Select(n => n.GetIPProperties())
            .OrderByDescending(p => p.GatewayAddresses.Count)
            .SelectMany(p => p.UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(u => u.Address.ToString());

    async Task<ServerStatus?> Answer(TimeSpan patience)
    {
        for (var until = DateTime.UtcNow + patience; ; await Task.Delay(300))
        {
            if (await on.Server(Port) is { } server) return server;
            if (!Active || DateTime.UtcNow > until) return null;
        }
    }

    int NoAnswer()
    {
        if (on.Read("systemctl", "show", Unit, "-p", "ExecMainStatus", "--value") == NoData)
            return Fail(L($"必要なデータがありません．Windowsで「ホストになる」を押すと生成される{Layout.CardMasterName}とengineフォルダを，このマシンの1つのフォルダにコピーしてから取り込んでください: sudo openverse import フォルダ",
                $"There is no card data. Hosting once on Windows makes {Layout.CardMasterName} and the engine folder. Copy both into one folder on this machine, then: sudo openverse import FOLDER"));
        on.Complain(L("サーバーが応答しません．ログ:", "The server does not answer. Its log:"));
        // The reason for a crash stands above a page of stack frames, and systemd may have tried again since
        var log = on.Read("journalctl", "-u", Unit, "-n", "300", "--no-pager").Split('\n').Where(l => !l.Contains("]:    at ")).ToList();
        var crash = log.FindLastIndex(l => l.Contains("Unhandled exception"));
        foreach (var line in crash < 0 ? log.TakeLast(15) : log.Skip(crash).Take(8)) on.Complain(line);
        return 1;
    }

    async Task<int> Start(string how = "start")
    {
        if (!Active && !on.Free(Port))
            return Fail(L($"{Port}番ポートは他のプログラムが使用しています．ポートを変更してから，もう一度起動してください: sudo openverse config port 番号",
                $"Port {Port} is taken by another program. Pick another one, then start again: sudo openverse config port NUMBER"));
        if (on.Run("systemctl", "enable", "--quiet", Unit) != 0 || on.Run("systemctl", how, Unit) != 0) return 1;
        return Describe(await Answer(on.Patience));
    }

    async Task<int> Stop()
    {
        if (!await MayCutOff()) return 1;
        var code = on.Run("systemctl", "disable", "--now", "--quiet", Unit);
        if (State == "failed") on.Run("systemctl", "reset-failed", Unit);
        if (code == 0) on.Say(L("サーバーを停止しました．", "The server is stopped."));
        return code;
    }

    async Task<bool> MayCutOff()
    {
        if (_yes || !Active) return true;
        var rooms = (await Answer(on.Glance))?.Rooms;
        if (rooms == 0 || !Active) return true;
        var why = rooms is null
            ? L("サーバーが応答しないため，使用中のルームの有無を確認できません．", "The server does not answer, so there may be rooms in use.")
            : L($"使用中のルームがあり ({rooms})，停止すると対戦が切断されます．", $"Rooms are in use ({rooms}), and this cuts them off.");
        if (on.Ask(why + L("続けますか？", " Go on?")) is { } answer) return _yes = answer;
        on.Complain(why + L("処理を中止しました (続行する場合は-yを付けてください)．", " Nothing was done. Add -y to do it anyway."));
        return false;
    }

    int List()
    {
        var width = Settings.All.Max(s => _settings.Get(s).Length) + 2;
        foreach (var s in Settings.All) on.Say($"{s.Name,-16}{_settings.Get(s).PadRight(width)}{L(s.Ja, s.En)}");
        return 0;
    }

    int Show(string name)
    {
        if (Find(name) is not { } setting) return 1;
        on.Say(_settings.Get(setting));
        return 0;
    }

    Setting? Find(string name)
    {
        var setting = Settings.All.FirstOrDefault(s => s.Name == name);
        var names = Settings.All.Select(s => s.Name);
        if (setting is null) on.Complain(L($"{name}という設定はありません．指定できるのは{string.Join("，", names)}です．", $"There is no setting called {name}, only {string.Join(", ", names)}."));
        return setting;
    }

    async Task<int> Change(string name, string value)
    {
        if (Find(name) is not { } setting) return 1;
        if ((value == "default" || value == setting.Default ? setting.Default : setting.Clean(value)) is not { } clean)
            return Fail(L($"{value}は指定できません．", $"{value} can't be used. ") + $"{setting.Name}: {L(setting.Ja, setting.En)}");
        var restart = clean != _settings.Get(setting) && Wanted;
        if (clean != _settings.Get(setting))
        {
            if (setting == Settings.All[0] && !on.Free(int.Parse(clean)))
                return Fail(L($"{clean}番ポートは他のプログラムが使用しています．", $"Port {clean} is taken by another program."));
            if (!await MayCutOff()) return 1;
            _settings.Set(setting, clean);
        }
        on.Say($"{setting.Name}: {clean}");
        return restart ? await Start("restart") : 0;
    }

    async Task<int> Import(string folder)
    {
        var (cards, engine) = (Path.Combine(folder, Layout.CardMasterName), Path.Combine(folder, "engine"));
        if (!GameData.Usable(cards)) return Fail(L($"{cards}が無いか，読み取れません．", $"{cards} is missing or can't be read."));
        if (!GameData.EngineUsable(engine)) return Fail(L($"{engine}フォルダが無いか，中身が足りません．", $"The folder {engine} is missing or incomplete."));
        if (!await MayCutOff()) return 1;
        var wanted = Wanted;
        // The service user owns this folder, so the service must not be running while root writes there
        if (Active) on.Run("systemctl", "stop", Unit);
        var copied = on.Run("mkdir", "-p", on.Data) == 0 && Copy(cards, Layout.CardMasterName) && Copy(engine, "engine");
        if (copied) on.Say(L("データを取り込みました．", "The card data is in place."));
        if (copied && !wanted) on.Say(L("サーバーを起動するには: sudo openverse start", "To start the server: sudo openverse start"));
        var started = wanted ? await Start() : 0;
        return copied ? started : 1;
    }

    bool Copy(string from, string name)
    {
        var (to, half) = (Path.Combine(on.Data, name), Path.Combine(on.Data, name + ".new"));
        if (on.Run("rm", "-rf", "--", half) != 0) return false;
        if (on.Run("cp", "-rL", "--", from, half) != 0 || on.Run("chmod", "-R", "u=rwX,go=rX", "--", half) != 0)
        {
            on.Run("rm", "-rf", "--", half);
            return false;
        }
        return on.Run("rm", "-rf", "--", to) == 0 && on.Run("mv", "--", half, to) == 0;
    }

    async Task<int> Update()
    {
        Update? update;
        try { update = await on.Newer(Package); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Fail(L($"新しいバージョンを確認できませんでした: {e.Message}", $"GitHub could not be asked for a newer version: {e.Message}"));
        }
        if (update is null)
        {
            on.Say(L($"最新版です ({BuildInfo.Version})．", $"This is the newest version ({BuildInfo.Version})."));
            return 0;
        }
        if (!await MayCutOff()) return 1;
        var folder = Directory.CreateTempSubdirectory("openverse-");
        try
        {
            var file = Path.Combine(folder.FullName, Package);
            on.Say(L($"{update.Version}をダウンロードしています．", $"Downloading {update.Version}."));
            if (!await on.Download(update, file, new Percent(on)))
                return Fail(L("ダウンロードしたファイルが公開されているものと一致しません．", "The download is not the file that was published."));
            // apt reads the file as a user of its own
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder.FullName, (UnixFileMode)0b111_101_101);
            return await Install(file);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return Fail(L($"ダウンロードできませんでした: {e.Message}", $"The download failed: {e.Message}"));
        }
        finally { folder.Delete(true); }
    }

    sealed class Percent(Machine on) : IProgress<int>
    {
        int _said;
        public void Report(int percent)
        {
            if (percent < _said + 25) return;
            _said = percent;
            on.Say($"{percent}%");
        }
    }

    async Task<int> Install(string file)
    {
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) return Fail(L($"{file}がありません．", $"There is no {file}."));
        if (on.Read("dpkg-deb", "-f", file, "Package") != "openverse") return Fail(L($"{file}はOpenVerseのパッケージではありません．", $"{file} is not an OpenVerse package."));
        if (!await MayCutOff()) return 1;
        var wanted = Wanted;
        // Without --reinstall a rebuild with the same number changes nothing. needrestart would touch other services
        var code = on.Run("env", "DEBIAN_FRONTEND=noninteractive", "NEEDRESTART_SUSPEND=1",
            "apt-get", "install", "-y", "--reinstall", "--allow-downgrades", "-o", "DPkg::Lock::Timeout=60", file);
        if (code != 0) return code;
        // This program has been replaced underneath, so the new one does the rest
        code = on.Run("/usr/bin/openverse", wanted ? "start" : "status");
        return wanted ? code : 0;
    }
}
