using System.Collections;
using System.Reflection;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// The relay and each board's context parse OPENVERSE_ENGINE_TWIN separately, so the two must agree
[Collection("Engine")]
public class TwinDefaultTests
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    [Theory]
    [InlineData(null, true)]
    [InlineData("1", true)]
    [InlineData("on", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData(" OFF ", false)]
    public void TwinUnlessTurnedOff(string? value, bool twin)
    {
        using var pin = EnvPin.Set("OPENVERSE_ENGINE_TWIN", value);
        Assert.Equal(twin, MirrorPair.TwinDriven);
    }

    [Fact]
    public void TheBoardIsBuiltTheWayTheRelayReadsTheSwitch()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var alc = new EngineContext("TWIN-SWITCH");
        var host = alc.LoadFromAssemblyPath(Fixtures.CopiedEngineHost);
        var match = host.GetType("OpenVerse.EngineHost.ShadowMatch")!;
        Assert.True((bool)match.GetMethod("Boot")!.Invoke(null, [csv])!, match.GetProperty("LastError")!.GetValue(null) as string);
        var live = (IDictionary)match.GetField("_live", Any)!.GetValue(null)!;

        foreach (var value in new string?[] { null, "0", "on", "off" })
        {
            using var pin = EnvPin.Set("OPENVERSE_ENGINE_TWIN", value);
            var h = (int)match.GetMethod("Create")!.Invoke(null, [7, true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 0, 0, 10, 10])!;
            Assert.True(h > 0, match.GetProperty("LastError")!.GetValue(null) as string);
            try
            {
                var board = live[h]!;
                Assert.Equal(MirrorPair.TwinDriven, (bool)board.GetType().GetField("Twin", Any)!.GetValue(board)!);
            }
            finally { match.GetMethod("Close")!.Invoke(null, [h]); }
        }
    }
}
