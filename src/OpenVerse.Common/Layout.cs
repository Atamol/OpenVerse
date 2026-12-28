namespace OpenVerse.Common;

// Program is what a build ships and may be read-only, Data is what this PC makes or a person keeps
public static class Layout
{
    public const string CardMasterName = "card_master_full.csv.gz";

    public static string Program { get; } = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    public static string Data { get; } = Environment.GetEnvironmentVariable("OPENVERSE_DATA") is { Length: > 0 } dir
        ? Path.GetFullPath(dir)
        // A Linux account without a ~/.local/share yet gets an empty path unless the check is off
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "OpenVerse");

    public static string Log => Path.Combine(Data, "log");
    public static string Client => Path.Combine(Data, "client");

    // A build made in the checkout has the card master and the game's assemblies next to it, and tests run on those
    public static string CardMasterDir =>
        File.Exists(Path.Combine(Data, CardMasterName)) ? Data : Path.Combine(Program, "data");

    public static string Engine =>
        File.Exists(Path.Combine(Data, "engine", "Assembly-CSharp.dll")) ? Path.Combine(Data, "engine") : Program;
}
