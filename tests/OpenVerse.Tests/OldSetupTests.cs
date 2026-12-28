using OpenVerse.Launcher;

namespace OpenVerse.Tests;

public class OldSetupTests
{
    const string Block = "# >>> openverse >>>\n10.0.0.5 utoongaize.shadowverse.jp\n:: utoongaize.shadowverse.jp\n10.0.0.5 shadowverse.akamaized.net\n:: shadowverse.akamaized.net\n";

    [Fact]
    public void OnlyTheOldLinesLeaveTheHostsFile() =>
        Assert.Equal("127.0.0.1 localhost\r\n10.0.0.9 nas\n",
            OldSetup.WithoutBlock("127.0.0.1 localhost\r\n" + Block + "# <<< openverse <<<\n10.0.0.9 nas\n"));

    [Fact]
    public void AMissingEndMarkCostsNobodyElseALine() =>
        Assert.Equal("127.0.0.1 localhost\n10.0.0.9 nas\n",
            OldSetup.WithoutBlock("127.0.0.1 localhost\n" + Block + "10.0.0.9 nas\n"));

    [Fact]
    public void AnUntouchedHostsFileStaysAsItIs() =>
        Assert.Equal("10.0.0.7 test.shadowverse.jp\r\n", OldSetup.WithoutBlock("10.0.0.7 test.shadowverse.jp\r\n"));
}
