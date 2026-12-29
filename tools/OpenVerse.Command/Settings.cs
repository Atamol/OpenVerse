using OpenVerse.Common;

namespace OpenVerse.Command;

public sealed record Setting(string Name, string Variable, string Default, Func<string, string?> Clean, string Ja, string En);

public sealed class Settings(string file)
{
    public static readonly Setting[] All =
    [
        // Ports below 1024 need root, and the service does not run as root
        new("port", "OPENVERSE_PORT", $"{HostAddress.DefaultPort}", v => Number(v, 1024, 65535),
            "ポート番号 (1024から65535)", "the port (1024 to 65535)"),
        new("rooms", "OPENVERSE_ENGINE_PAIRS", "auto", v => Number(v, 1, 1000),
            "ルーム数の上限 (1から1000，autoでは空きメモリだけで決まる)", "the most rooms in use at once (1 to 1000), auto leaves it to the free memory"),
        new("battle-address", "OPENVERSE_NODE_URL", "none", Address,
            "バトルサーバーのアドレス (host:port，APIと異なるときに指定する)", "where battles connect to, if not to the same address (host:port)"),
        new("log-frames", "OPENVERSE_LOG_FRAMES", "off", v => v is "on" ? v : null,
            "対戦のメッセージをすべてログに出力する (onかoff)", "keep every message of a battle in the log (on or off)"),
    ];

    static string? Number(string text, int from, int to) =>
        int.TryParse(text, out var n) && n >= from && n <= to ? n.ToString() : null;

    static string? Address(string text) =>
        HostAddress.Read(text) is { } address && Uri.TryCreate($"http://{address}/", UriKind.Absolute, out _) ? address : null;

    public string Get(Setting setting) =>
        Lines().Where(l => Names(l, setting)).Select(l => l[(l.IndexOf('=') + 1)..].Trim().Trim('"', '\'')).LastOrDefault(v => v.Length > 0) ?? setting.Default;

    public void Set(Setting setting, string value)
    {
        var lines = Lines().Where(l => !Names(l, setting)).ToList();
        if (value != setting.Default) lines.Add($"{setting.Variable}={value}");
        if (lines.Count == 0) { File.Delete(file); return; }
        File.WriteAllLines(file + ".new", lines);
        File.Move(file + ".new", file, true);
    }

    string[] Lines() => File.Exists(file) ? File.ReadAllLines(file) : [];

    static bool Names(string line, Setting setting) => line.Split('=') is [var name, _, ..] && name.Trim() == setting.Variable;
}
