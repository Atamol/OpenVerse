using OpenVerse.Common;

namespace OpenVerse.Tests;

public class CardCostMapTests
{
    static string? DataDir() => Fixtures.DataDir();

    [Fact]
    public void MissingMasterYieldsEmptyMap()
    {
        Assert.Empty(CardCostMap.Load(Path.Combine(Path.GetTempPath(), "openverse-no-such-dir")));
    }

    [Fact]
    public void SpellboostCardHasItsStep()
    {
        if (DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        var c = map[709314010];
        Assert.Equal(5, c.BaseCost);
        Assert.Equal(1, c.SpellboostStep);
    }

    [Fact]
    public void NonSpellboostCardHasNoStep()
    {
        if (DataDir() is not { } dir) return;
        var c = CardCostMap.Load(dir)[130124010];
        Assert.Equal(1, c.BaseCost);
        Assert.Equal(0, c.SpellboostStep);
    }

    [Fact]
    public void CostsAreSaneAcrossTheWholeMaster()
    {
        if (DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        Assert.True(map.Count > 10000);
        // A few unplayable specials sit at 30. Anything wilder means the column index drifted
        Assert.All(map.Values, c => Assert.InRange(c.BaseCost, 0, 30));
        // UnreadableStep (-1) means the card has a when_spell_charge cost_change whose step would not parse
        Assert.All(map.Values, c => Assert.InRange(c.SpellboostStep, CardCostMap.UnreadableStep, 5));
        // Spellboost discounts are a small minority, but 0 means the parse broke
        Assert.InRange(map.Values.Count(c => c.SpellboostStep > 0), 1, 400);
        // The relay declines to price anything in here, so a jump means the option column changed shape
        Assert.InRange(map.Values.Count(c => c.SpellboostStep == CardCostMap.UnreadableStep), 0, 50);
        // ClanType runs 0 (neutral) to 8
        Assert.All(map.Values, c => Assert.InRange(c.Clan, 0, 8));
        Assert.Equal((0, 6), (map[108031020].Clan, map[107611020].Clan));
    }

    // A few rows carry a -1/-99 sentinel for a cost, and pricing off one would pin a bogus cost on the peer
    [Fact]
    public void SentinelCostRowsAreExcluded()
    {
        if (DataDir() is not { } dir) return;
        Assert.DoesNotContain(CardCostMap.Load(dir).Values, c => c.BaseCost < 0);
    }

    // A charge discount does not count, and neither does a change IsSend lets through, such as one on return to hand
    [Fact]
    public void HandSelfCostChangeIsFlagged()
    {
        if (DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        Assert.True(map[125331020].HandSelfCostChange);
        Assert.True(map[109331010].HandSelfCostChange);
        Assert.False(map[709314010].HandSelfCostChange);
        Assert.False(map[125141020].HandSelfCostChange);
        // パラダイムシフト and 131841020 write it as target=hand_self
        Assert.True(map[900814010].HandSelfCostChange);
        Assert.True(map[131841020].HandSelfCostChange);
        // Their cost changes only at the draw of an opened card or on return to hand, and IsSend lets both through
        Assert.False(map[123841020].HandSelfCostChange);
        Assert.False(map[132841010].HandSelfCostChange);
        Assert.False(map[131641020].HandSelfCostChange);
        // about 210 in the master
        Assert.InRange(map.Values.Count(c => c.HandSelfCostChange), 150, 300);
    }
}
