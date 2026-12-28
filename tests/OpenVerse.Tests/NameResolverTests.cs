using OpenVerse.Common;

namespace OpenVerse.Tests;

public class NameResolverTests
{
    [Fact]
    public void TheLaunchersNameWinsOverSteam()
    {
        var was = Environment.GetEnvironmentVariable("OPENVERSE_NAME");
        Environment.SetEnvironmentVariable("OPENVERSE_NAME", "Someone");
        try { Assert.Equal("Someone", NameResolver.Resolve()); }
        finally { Environment.SetEnvironmentVariable("OPENVERSE_NAME", was); }
    }

    [Fact]
    public void SteamPersonaDoesNotThrow()
    {
        var ex = Record.Exception(() => NameResolver.FromSteam());
        Assert.Null(ex);
    }

    const string TwoAccounts = """
        "users"
        {
        	"76561190000000001"
        	{
        		"AccountName"		"first"
        		"PersonaName"		"First"
        		"MostRecent"		"0"
        	}
        	"76561190000000002"
        	{
        		"AccountName"		"second"
        		"PersonaName"		"Second"
        		"MostRecent"		"1"
        	}
        }
        """;

    [Fact]
    public void PicksTheMostRecentAccountNotTheFirst()
    {
        Assert.Equal("Second", NameResolver.PersonaFromVdf(TwoAccounts));
    }

    [Fact]
    public void FallsBackToTheOnlyPersonaWhenNoneIsFlagged()
    {
        var vdf = TwoAccounts.Replace("\"MostRecent\"\t\t\"1\"", "\"MostRecent\"\t\t\"0\"");
        Assert.Equal("First", NameResolver.PersonaFromVdf(vdf));
    }
}
