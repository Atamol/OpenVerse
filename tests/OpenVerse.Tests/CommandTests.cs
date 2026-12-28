using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenVerse.Command;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public sealed class CommandTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("ov-command-").FullName;
    readonly Fake _on;

    public CommandTests() => _on = new(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    sealed class Fake(string dir) : Command.Machine
    {
        public string State = "inactive";
        public string Package = "openverse";
        public string ExitStatus = "0";
        public string Log = "";
        public bool IsRoot = true, PortFree = true, Published = true, Engine = true, Hung;
        public bool? Answer;
        public int Rooms;
        public string? Fails;
        public Update? Release;
        public readonly List<string> Done = [], Said = [];
        public string? Downloaded;

        public override bool Root => IsRoot;
        public override string Settings => Path.Combine(dir, "settings");
        public override string Data => Path.Combine(dir, "data");
        public override TimeSpan Glance => TimeSpan.Zero;
        public override TimeSpan Patience => TimeSpan.Zero;
        public override void Say(string line) => Said.Add(line);
        public override void Complain(string line) => Said.Add(line);
        public override bool? Ask(string question) { Said.Add(question); return Answer; }
        public override bool Free(int port) => PortFree;
        public override Task<ServerStatus?> Server(int port) =>
            Task.FromResult(State == "active" && !Hung ? new ServerStatus("0.5.0", DateTimeOffset.UtcNow, Rooms, 4, Engine, 400 << 20) : null);
        public override Task<Update?> Newer(string file) => Task.FromResult(Release);

        public override Task<bool> Download(Update update, string to, IProgress<int> progress)
        {
            File.WriteAllText(Downloaded = to, "deb");
            return Task.FromResult(Published);
        }

        public override string Read(string program, params string[] args) =>
            program == "dpkg-deb" ? Package : program == "journalctl" ? Log : args.Contains("ExecMainStatus") ? ExitStatus : State;

        public override int Run(string program, params string[] args)
        {
            var line = $"{program} {string.Join(' ', args)}";
            Done.Add(line);
            if (Fails is not null && line.StartsWith(Fails, StringComparison.Ordinal)) return 1;
            if (program != "systemctl") return 0;
            if (args[0] is "start" or "restart") State = ExitStatus == "0" ? "active" : "failed";
            if (args[0] is "stop" or "disable" && State != "failed") State = "inactive";
            if (args[0] == "reset-failed") State = "inactive";
            return 0;
        }
    }

    Task<int> Run(params string[] args) => new Commands(_on).Run(args);
    string? Saved => File.Exists(_on.Settings) ? File.ReadAllText(_on.Settings).ReplaceLineEndings("\n") : null;
    bool Did(string start) => _on.Done.Any(d => d.StartsWith(start, StringComparison.Ordinal));

    [Theory]
    [InlineData("port", "3005", "OPENVERSE_PORT=3005")]
    [InlineData("rooms", "4", "OPENVERSE_ENGINE_PAIRS=4")]
    [InlineData("battle-address", "http://battle.example.com:443/", "OPENVERSE_NODE_URL=battle.example.com:443")]
    [InlineData("log-frames", "on", "OPENVERSE_LOG_FRAMES=on")]
    public async Task ASettingIsKeptAndCanBeReset(string name, string value, string line)
    {
        Assert.Equal(0, await Run("config", name, value));
        Assert.Equal(line + "\n", Saved);
        Assert.Equal(0, await Run("config", name, "default"));
        Assert.Null(Saved);
    }

    [Theory]
    [InlineData("port", "80")]
    [InlineData("port", "70000")]
    [InlineData("port", "3005 #")]
    [InlineData("rooms", "0")]
    [InlineData("rooms", "many")]
    [InlineData("battle-address", "a b")]
    [InlineData("battle-address", "example.com:port")]
    [InlineData("log-frames", "yes")]
    [InlineData("name", "x")]
    public async Task AValueTheServerCannotUseIsRefused(string name, string value)
    {
        _on.State = "active";
        Assert.Equal(1, await Run("config", name, value));
        Assert.Null(Saved);
        Assert.Empty(_on.Done);
    }

    [Fact]
    public async Task LinesOfSomebodyElseStay()
    {
        File.WriteAllText(_on.Settings, "# mine\nOPENVERSE_PORT=\"3005\"\nOPENVERSE_ENGINE_SPIN=1\n");
        await Run("config", "port");
        Assert.Equal("3005", _on.Said.Single());
        await Run("config", "port", "3006");
        Assert.Equal("# mine\nOPENVERSE_ENGINE_SPIN=1\nOPENVERSE_PORT=3006\n", Saved);
        await Run("config", "port", "default");
        Assert.Equal("# mine\nOPENVERSE_ENGINE_SPIN=1\n", Saved);
    }

    [Fact]
    public async Task ARunningServerTakesANewSettingAtOnce()
    {
        await Run("config", "rooms", "3");
        Assert.False(Did("systemctl"));
        _on.State = "active";
        await Run("config", "rooms", "3");
        Assert.False(Did("systemctl"));
        Assert.Equal(0, await Run("config", "rooms", "2"));
        Assert.True(Did("systemctl restart"));
    }

    [Fact]
    public async Task ATakenPortIsRefused()
    {
        _on.PortFree = false;
        Assert.Equal(1, await Run("config", "port", "3005"));
        Assert.Null(Saved);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("update", "new.deb")]
    [InlineData("import", "cards")]
    [InlineData("config", "rooms", "2")]
    public async Task NobodyIsCutOffUnasked(params string[] command)
    {
        CardData("cards");
        File.WriteAllText(Path.Combine(_dir, "new.deb"), "");
        command = [.. command.Select(w => w is "new.deb" or "cards" ? Path.Combine(_dir, w) : w)];

        foreach (var hung in new[] { true, false })
        {
            (_on.State, _on.Rooms, _on.Hung, _on.Answer) = ("active", hung ? 0 : 2, hung, null);
            Assert.Equal(1, await Run(command));
            _on.Answer = false;
            Assert.Equal(1, await Run(command));
            Assert.Empty(_on.Done);
            Assert.Null(Saved);
        }

        _on.Answer = true;
        Assert.Equal(0, await Run(command));
        Assert.NotEmpty(_on.Done);

        _on.Done.Clear();
        (_on.State, _on.Answer) = ("active", null);
        await Run([.. command[..^1], command[^1] == "2" ? "3" : command[^1], "-y"]);
        Assert.NotEmpty(_on.Done);
    }

    [Fact]
    public async Task AnEmptyServerIsRestartedWithoutAQuestion()
    {
        _on.State = "active";
        Assert.Equal(0, await Run("restart"));
        Assert.True(Did("systemctl restart"));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("update")]
    [InlineData("import", "x")]
    [InlineData("restart")]
    [InlineData("config", "port", "3005")]
    public async Task ChangesNeedRoot(params string[] command)
    {
        _on.IsRoot = false;
        Assert.Equal(1, await Run(command));
        Assert.Contains($"sudo openverse {string.Join(' ', command)}", _on.Said.Single());
        Assert.Empty(_on.Done);
    }

    [Fact]
    public async Task LookingNeedsNoRoot()
    {
        (_on.IsRoot, _on.State, _on.Rooms) = (false, "active", 2);
        Assert.Equal(0, await Run("status"));
        Assert.Contains(_on.Said, s => s.Contains("2 (") && s.Contains('4'));
        Assert.Contains(_on.Said, s => s.Contains("400 MB"));
        Assert.Equal(0, await Run("config"));
        Assert.Equal(0, await Run("log", "-f"));
        Assert.Equal("journalctl -u openverse -f", _on.Done.Single());
    }

    [Fact]
    public async Task TheListKeepsLongValuesApart()
    {
        await Run("config", "battle-address", "battle.example.com:443");
        _on.Said.Clear();
        await Run("config");
        Assert.Contains(_on.Said, s => s.StartsWith("battle-address  battle.example.com:443  ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartingLastsPastAReboot()
    {
        Assert.Equal(0, await Run("start"));
        Assert.True(Did("systemctl enable"));
        await Run("stop");
        Assert.True(Did("systemctl disable --now"));
        _on.Done.Clear();
        Assert.Equal(0, await Run("restart"));
        Assert.True(Did("systemctl enable"));
    }

    [Fact]
    public async Task AServerWithoutCardDataSaysWhatToDo()
    {
        _on.ExitStatus = "78";
        Assert.Equal(1, await Run("start"));
        Assert.Contains("openverse import", _on.Said.Last());

        _on.ExitStatus = "0";
        Assert.Equal(0, await Run("import", CardData("cards")));
        Assert.Equal("active", _on.State);
    }

    [Fact]
    public async Task ACrashIsShownWithItsReason()
    {
        const string prefix = "Jan 01 00:00:00 host OpenVerse.Api[1]:";
        _on.ExitStatus = "134";
        _on.Log = $"{prefix} Unhandled exception. the reason\n" + string.Concat(Enumerable.Repeat($"{prefix}    at Some.Method()\n", 40))
                  + string.Concat(Enumerable.Repeat($"{prefix} starting again\n", 40));
        Assert.Equal(1, await Run("start"));
        Assert.Contains(_on.Said, s => s.EndsWith("the reason", StringComparison.Ordinal));
        Assert.DoesNotContain(_on.Said, s => s.Contains("Some.Method"));
    }

    [Fact]
    public async Task StartSaysWhenThePortIsTaken()
    {
        _on.PortFree = false;
        Assert.Equal(1, await Run("start"));
        Assert.Contains("openverse config port", _on.Said.Single());
        Assert.Empty(_on.Done);
        // The running server holds the port itself
        _on.State = "active";
        Assert.Equal(0, await Run("restart"));
    }

    [Fact]
    public async Task StatusTellsStoppedFromBroken()
    {
        _on.Log = "the log";
        Assert.Equal(1, await Run("status"));
        Assert.DoesNotContain("the log", _on.Said);
        (_on.State, _on.ExitStatus) = ("failed", "134");
        Assert.Equal(1, await Run("status"));
        Assert.Contains("the log", _on.Said);

        await Run("stop");
        _on.Said.Clear();
        Assert.Equal(1, await Run("status"));
        Assert.DoesNotContain("the log", _on.Said);
    }

    [Fact]
    public async Task StatusTellsWhenBattlesRunWithoutTheEngine()
    {
        _on.State = "active";
        await Run("status");
        Assert.DoesNotContain(_on.Said, s => s.Contains("Engine"));
        _on.Engine = false;
        await Run("status");
        Assert.Contains(_on.Said, s => s.Contains("Engine"));
    }

    string CardData(string name)
    {
        var folder = Path.Combine(_dir, name);
        var engine = Path.Combine(folder, "engine");
        Directory.CreateDirectory(Path.Combine(engine, "framework"));
        File.WriteAllBytes(Path.Combine(engine, "Assembly-CSharp.dll"), RefersTo("mscorlib", "UnityEngine.CoreModule", "UnityEngine.UI", "zxing.unity"));
        foreach (var file in new[] { "UnityEngine.UI", "zxing.unity", "framework/mscorlib", "framework/System", "framework/System.Core" })
            File.WriteAllText(Path.Combine(engine, file + ".dll"), "");
        File.Copy(Path.Combine(Layout.CardMasterDir, Layout.CardMasterName), Path.Combine(folder, Layout.CardMasterName));
        return folder;
    }

    static byte[] RefersTo(params string[] assemblies)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Assembly-CSharp.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        foreach (var name in assemblies) metadata.AddAssemblyReference(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, default, default);
        var file = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(file);
        return file.ToArray();
    }

    [Theory]
    [InlineData("engine/Assembly-CSharp.dll")]
    [InlineData("engine/zxing.unity.dll")]
    [InlineData("engine/framework/mscorlib.dll")]
    [InlineData(Layout.CardMasterName)]
    public async Task ImportRefusesAFolderThatIsNotAllThere(string file)
    {
        _on.State = "active";
        var folder = CardData("cards");
        Assert.Equal(0, await Run("import", folder));
        _on.Done.Clear();

        file = Path.Combine(folder, file);
        File.WriteAllText(file, "cut off");
        if (file.EndsWith("Assembly-CSharp.dll", StringComparison.Ordinal) || file.EndsWith(".gz", StringComparison.Ordinal)) Assert.Equal(1, await Run("import", folder));
        File.Delete(file);
        Assert.Equal(1, await Run("import", folder));
        Assert.Empty(_on.Done);
    }

    [Fact]
    public async Task AFailedImportLeavesTheServerRunningOnTheOldData()
    {
        var folder = CardData("cards");
        (_on.State, _on.Fails) = ("active", "cp");
        Assert.Equal(1, await Run("import", folder));
        Assert.Equal("active", _on.State);
        var old = Path.Combine(_on.Data, Layout.CardMasterName);
        Assert.DoesNotContain(_on.Done, d => d.StartsWith("mv", StringComparison.Ordinal) || d == $"rm -rf -- {old}");
        Assert.Equal(2, _on.Done.Count(d => d == $"rm -rf -- {old}.new"));
        _on.Fails = null;
        Assert.Equal(0, await Run("import", folder));
        Assert.Equal("active", _on.State);
    }

    [Fact]
    public async Task UpdateInstallsWhatWasPublished()
    {
        Assert.Equal(0, await Run("update"));
        Assert.Empty(_on.Done);

        _on.Release = new("9.0.0", "https://example.com/openverse_amd64.deb", "00");
        Assert.Equal(0, await Run("update"));
        Assert.Contains(_on.Done, d => d.Contains("apt-get install") && d.EndsWith(_on.Downloaded!, StringComparison.Ordinal));
        Assert.False(File.Exists(_on.Downloaded));

        _on.Done.Clear();
        _on.Published = false;
        Assert.Equal(1, await Run("update"));
        Assert.Empty(_on.Done);
    }

    [Theory]
    [InlineData("inactive", "status")]
    [InlineData("active", "start")]
    [InlineData("failed", "start")]
    public async Task UpdateLeavesTheServerAsItWasMeantToBe(string state, string then)
    {
        var file = Path.Combine(_dir, "new.deb");
        File.WriteAllText(file, "");
        _on.State = state;
        Assert.Equal(0, await Run("update", file));
        Assert.Equal($"/usr/bin/openverse {then}", _on.Done.Last());
    }

    [Fact]
    public async Task UpdateRefusesAPackageOfSomethingElse()
    {
        var file = Path.Combine(_dir, "other.deb");
        Assert.Equal(1, await Run("update", file));
        File.WriteAllText(file, "");
        _on.Package = "other";
        Assert.Equal(1, await Run("update", file));
        Assert.Empty(_on.Done);
    }

    [Theory]
    [InlineData("ja", "使い方")]
    [InlineData("de", "Usage")]
    public async Task HelpFollowsTheLanguage(string language, string word)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new(language);
            Assert.Equal(0, await Run());
            Assert.Equal(2, await Run("stats"));
        }
        finally { CultureInfo.CurrentUICulture = before; }
        Assert.All(_on.Said, s => Assert.StartsWith(word, s));
    }

    sealed class From(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, go) => { context.Connection.RemoteIpAddress = address; return go(context); });
            next(app);
        };
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1:3001", HttpStatusCode.OK)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1", HttpStatusCode.OK)]
    [InlineData("192.0.2.1", "127.0.0.1", HttpStatusCode.NotFound)]
    // a tunnel on the same machine
    [InlineData("127.0.0.1", "play.example.com", HttpStatusCode.NotFound)]
    public async Task OnlyTheMachineItselfSeesHowBusyTheServerIs(string from, string host, HttpStatusCode expected)
    {
        await using var app = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new From(IPAddress.Parse(from)))));
        Assert.Equal(expected, (await app.CreateClient().GetAsync($"http://{host}/openverse/status")).StatusCode);
    }
}
