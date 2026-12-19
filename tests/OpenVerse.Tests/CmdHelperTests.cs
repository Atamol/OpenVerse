using OpenVerse.Common;

namespace OpenVerse.Tests;

public class CmdHelperTests
{
    // CmdHelper's registry is static and rejects a duplicate flag, so each test needs a key and a flag of its own
    enum Key
    {
        ReadArgRoundTrip, MissingFlagIsNull, TrailingFlagWithNoValueIsNull, LastTokenOverallIsNull,
        AliasPrimary, DuplicateFirst, DuplicateSecond, HasFlagPresent, HasFlagAbsent,
        HasFlagIgnoresTakesValue, ManTakesValue, ManSwitch, NeverRegistered,
    }

    [Fact]
    public void ReadArgReturnsTheTokenAfterTheFlag()
    {
        CmdHelper.RegisterArg(Key.ReadArgRoundTrip, new CommandExplanation("d", "readargroundtrip"));
        Assert.Equal("bar", CmdHelper.ReadArg(["--readargroundtrip", "bar"], Key.ReadArgRoundTrip));
    }

    [Fact]
    public void MissingFlagReturnsNull()
    {
        CmdHelper.RegisterArg(Key.MissingFlagIsNull, new CommandExplanation("d", "missingflagisnull"));
        Assert.Null(CmdHelper.ReadArg(["--something-else", "bar"], Key.MissingFlagIsNull));
    }

    [Fact]
    public void FlagPresentWithNoTrailingValueReturnsNull()
    {
        CmdHelper.RegisterArg(Key.TrailingFlagWithNoValueIsNull, new CommandExplanation("d", "trailingflagwithnovalueisnull"));
        Assert.Null(CmdHelper.ReadArg(["--trailingflagwithnovalueisnull"], Key.TrailingFlagWithNoValueIsNull));
    }

    [Fact]
    public void FlagAsTheLastOfSeveralTokensStillReturnsNull()
    {
        CmdHelper.RegisterArg(Key.LastTokenOverallIsNull, new CommandExplanation("d", "lasttokenoverallisnull"));
        Assert.Null(CmdHelper.ReadArg(["--unrelated", "x", "--lasttokenoverallisnull"], Key.LastTokenOverallIsNull));
    }

    [Fact]
    public void ReadArgOnAnUnregisteredKeyThrows()
    {
        Assert.Throws<InvalidOperationException>(() => { CmdHelper.ReadArg(["--anything"], Key.NeverRegistered); });
    }

    [Fact]
    public void HasFlagOnAnUnregisteredKeyThrows()
    {
        Assert.Throws<InvalidOperationException>(() => CmdHelper.HasFlag(["--anything"], Key.NeverRegistered));
    }

    [Fact]
    public void AliasesAllResolveToTheSameArg()
    {
        CmdHelper.RegisterArg(Key.AliasPrimary, new CommandExplanation("d", "aliasprimary", "-ap"));
        Assert.Equal("v1", CmdHelper.ReadArg(["-ap", "v1"], Key.AliasPrimary));
        Assert.Equal("v2", CmdHelper.ReadArg(["--aliasprimary", "v2"], Key.AliasPrimary));
    }

    [Fact]
    public void DuplicateCommandAcrossTwoKeysThrows()
    {
        CmdHelper.RegisterArg(Key.DuplicateFirst, new CommandExplanation("d", "duplicatecommand"));
        Assert.Throws<InvalidOperationException>(() =>
            CmdHelper.RegisterArg(Key.DuplicateSecond, new CommandExplanation("d", "duplicatecommand")));
    }

    [Fact]
    public void CommandExplanationWithNoCommandsThrows()
    {
        Assert.Throws<ArgumentException>(() => new CommandExplanation("no commands given"));
    }

    [Fact]
    public void HasFlagTrueWhenPresentWithNoValue()
    {
        CmdHelper.RegisterArg(Key.HasFlagPresent, new CommandExplanation("d", "hasflagpresent") { TakeValue = false });
        Assert.True(CmdHelper.HasFlag(["--hasflagpresent"], Key.HasFlagPresent));
    }

    [Fact]
    public void HasFlagFalseWhenAbsent()
    {
        CmdHelper.RegisterArg(Key.HasFlagAbsent, new CommandExplanation("d", "hasflagabsent") { TakeValue = false });
        Assert.False(CmdHelper.HasFlag(["--something-else"], Key.HasFlagAbsent));
    }

    [Fact]
    public void HasFlagWorksRegardlessOfTakesValue()
    {
        CmdHelper.RegisterArg(Key.HasFlagIgnoresTakesValue, new CommandExplanation("d", "hasflagignorestakesvalue"));
        Assert.True(CmdHelper.HasFlag(["--hasflagignorestakesvalue", "some-value"], Key.HasFlagIgnoresTakesValue));
    }

    [Fact]
    public void GenerateManShowsValuePlaceholderOnlyWhenTakesValue()
    {
        CmdHelper.RegisterArg(Key.ManTakesValue, new CommandExplanation("takes a value", "mantakesvalue"));
        CmdHelper.RegisterArg(Key.ManSwitch, new CommandExplanation("is a switch", "manswitch") { TakeValue = false });
        var man = CmdHelper.GenerateMan();
        Assert.Contains("--mantakesvalue  <value>", man);
        Assert.Contains("is a switch", man);
        Assert.DoesNotContain("--manswitch  <value>", man);
    }
}
