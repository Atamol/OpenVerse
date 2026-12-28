using System.Linq;
using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

public class CardTextMarkupTests
{
    [Fact]
    public void SegmentizeSplitsPlainAndHyperlinkSegmentsInOrder()
    {
        var raw = "自分の場に[u][ffcd45]呼応の使い魔[-][/u]を1体出す。";

        var segments = CardTextMarkup.Segmentize(raw);

        Assert.Equal(3, segments.Count);
        Assert.Equal("自分の場に", segments[0].Text);
        Assert.False(segments[0].IsHyperlink);
        Assert.Equal("呼応の使い魔", segments[1].Text);
        Assert.True(segments[1].IsHyperlink);
        Assert.Equal("を1体出す。", segments[2].Text);
        Assert.False(segments[2].IsHyperlink);
    }

    [Fact]
    public void SegmentizeHandlesTextWithNoHyperlinksAtAll()
    {
        var segments = CardTextMarkup.Segmentize("特に効果は無い。");

        Assert.Single(segments);
        Assert.Equal("特に効果は無い。", segments[0].Text);
        Assert.False(segments[0].IsHyperlink);
    }

    [Fact]
    public void SegmentizeConcatenatedTextEqualsStripNotation()
    {
        var raw = "[u][ffcd45]攻撃時[-][/u] 相手のリーダーに2ダメージ。[u][ffcd45]ツインプリズナー・グラス[-][/u]と合体する。";

        var segments = CardTextMarkup.Segmentize(raw);
        var reassembled = string.Concat(segments.Select(s => s.Text));

        Assert.Equal(CardTextMarkup.StripNotation(raw), reassembled);
    }

    [Fact]
    public void SegmentizeStripsNestedNotationInsidePlainSegments()
    {
        var raw = "[rub<るろう>]流浪[/rub]の傭兵";

        var segments = CardTextMarkup.Segmentize(raw);

        Assert.Single(segments);
        Assert.Equal("流浪の傭兵", segments[0].Text);
        Assert.False(segments[0].IsHyperlink);
    }

    [Fact]
    public void SegmentizeCapturesTheHyperlinkTagsColor()
    {
        var raw = "自分の場に[u][ffcd45]呼応の使い魔[-][/u]を1体出す。";

        var segments = CardTextMarkup.Segmentize(raw);

        Assert.Equal(3, segments.Count);
        Assert.Null(segments[0].ColorHex);
        Assert.Equal("呼応の使い魔", segments[1].Text);
        Assert.Equal("ffcd45", segments[1].ColorHex);
        Assert.False(segments[1].IsBold);
        Assert.Null(segments[2].ColorHex);
    }

    [Fact]
    public void SegmentizeConcatenatedTextWithColorsEqualsStripNotation()
    {
        var raw = "[u][524522]グレー[-][/u]の効果と[u][ffcd45]通常[-][/u]の効果。";

        var segments = CardTextMarkup.Segmentize(raw);
        var reassembled = string.Concat(segments.Select(s => s.Text));

        Assert.Equal(CardTextMarkup.StripNotation(raw), reassembled);
    }

    [Fact]
    public void SegmentizeMarksBareColorTagAsNonHyperlink()
    {
        var raw = "進化前と同じ能力。\n\n[c8c8b0ff]※このカードは「クイックブレーダー」として扱う。[-]";

        var segments = CardTextMarkup.Segmentize(raw);

        var colored = segments.Single(s => s.ColorHex is not null);
        Assert.Equal("c8c8b0ff", colored.ColorHex);
        Assert.Equal("※このカードは「クイックブレーダー」として扱う。", colored.Text);
        Assert.False(colored.IsHyperlink);
        Assert.False(colored.IsBold);
    }

    [Fact]
    public void SegmentizeMarksBoldTagAsBoldHyperlink()
    {
        var raw = "[b]呼応の使い魔[/b]の効果。";

        var segments = CardTextMarkup.Segmentize(raw);

        Assert.Equal(2, segments.Count);
        Assert.Equal("呼応の使い魔", segments[0].Text);
        Assert.True(segments[0].IsHyperlink);
        Assert.True(segments[0].IsBold);
        Assert.False(segments[1].IsBold);
    }

    [Fact]
    public void SegmentizeDoesNotMarkPlainHyperlinkAsBold()
    {
        var raw = "[u][ffcd45]呼応の使い魔[-][/u]の効果。";

        var segments = CardTextMarkup.Segmentize(raw);

        Assert.True(segments[0].IsHyperlink);
        Assert.False(segments[0].IsBold);
    }

    // SD_810844020 in the game's texts has one [-] too many right before [/u]
    [Fact]
    public void SegmentizeAbsorbsARedundantDashBeforeTheHyperlinkCloser()
    {
        var raw = "さらに、[u][ffcd45]神器の使者[-][-][/u]1体を出す。";

        var segments = CardTextMarkup.Segmentize(raw);

        var link = segments.Single(s => s.IsHyperlink);
        Assert.Equal("神器の使者", link.Text);
        Assert.DoesNotContain("[-]", string.Concat(segments.Select(s => s.Text)));
    }

    [Fact]
    public void SegmentizeAbsorbsMultipleRedundantDashesBeforeTheHyperlinkCloser()
    {
        var raw = "[u][ffcd45]ディフェンスモード[-][-][-][/u]に進化する。";

        var segments = CardTextMarkup.Segmentize(raw);

        var link = segments.Single(s => s.IsHyperlink);
        Assert.Equal("ディフェンスモード", link.Text);
    }

    // SD_810844060 has a tier digit before [/u], which is not part of the card's name
    [Fact]
    public void SegmentizeAbsorbsATierDigitBeforeTheHyperlinkCloser()
    {
        var raw = "さらに、[u][ffcd45]神器の使者[2][-][/u]1体を出す。";

        var segments = CardTextMarkup.Segmentize(raw);

        var link = segments.Single(s => s.IsHyperlink);
        Assert.Equal("神器の使者", link.Text);
    }

    [Fact]
    public void SegmentizeAbsorbsARedundantDashBeforeTheBoldCloser()
    {
        var raw = "Evolve into [b]Lævateinn Dragon, Defense Form[-][-][/b].";

        var segments = CardTextMarkup.Segmentize(raw);

        var link = segments.Single(s => s.IsBold);
        Assert.Equal("Lævateinn Dragon, Defense Form", link.Text);
    }

    [Theory]
    [InlineData("[u]When [b]Evolved[/b]:[/u] Draw a card.", "When Evolved: Draw a card.")]
    [InlineData("[b]Fanfare[/b]:[/b] Draw a card.", "Fanfare: Draw a card.")]
    [InlineData("[555555]Draw a card.", "Draw a card.")]
    public void SegmentizeDropsTagsThatStandAlone(string raw, string shown)
    {
        var segments = CardTextMarkup.Segmentize(raw);

        Assert.Equal(shown, string.Concat(segments.Select(s => s.Text)));
    }

    [Fact]
    public void ExtractHyperlinkTargetsAbsorbsDecoyTokensTooSoNameLookupsResolve()
    {
        var raw = "・[u][ffcd45]神器の使者[-][-][/u]1体を出す。\n・[u][ffcd45]神器の番人[2][-][/u]1体を出す。";

        var targets = CardTextMarkup.ExtractHyperlinkTargets(raw);

        Assert.Equal(["神器の使者", "神器の番人"], targets);
    }

    // Every value starts at 0 except for the counters that count down from what a card needs
    [Theory]
    [InlineData("Draw <<{me.hand_self.count}>> cards.", "Draw 0 cards.")]
    [InlineData("Deal <<CHARGE_COUNT+3>> damage.", "Deal 3 damage.")]
    [InlineData("Deal <<CHARGE_COUNT>> damage.", "Deal 0 damage.")]
    [InlineData("Union Burst (<<union_burst_count>>)", "Union Burst (10)")]
    [InlineData("Skybound Art (<<skybound_art_count>>)", "Skybound Art (10)")]
    [InlineData("Super Skybound Art (<<super_skybound_art_count>>)", "Super Skybound Art (15)")]
    [InlineData("[ffcd45]<<CHARGE_COUNT+3>>[-] damage", "3 damage")]
    [InlineData("A card without values.", "A card without values.")]
    public void FillInShowsTheValuesOfAFreshCard(string raw, string shown)
    {
        Assert.Equal(shown, CardTextMarkup.FillIn(raw));
    }

    [Theory]
    [InlineData("<<{me.rally_count}>=10?Storm.?>>Draw a card.", "Storm.Draw a card.")]
    [InlineData("<<${me.rally_count}>=10?Storm.?>>Draw a card.", "Draw a card.")]
    [InlineData("<<{me.count}+1??(<<{me.rally_count}>>/10)\n>>Draw a card.", "Draw a card.")]
    [InlineData("<<${me.count}+1??(<<{me.rally_count}>>/10)\n>>Draw a card.", "(0/10)\nDraw a card.")]
    public void FillInPicksOneSideOfACondition(string raw, string shown)
    {
        Assert.Equal(shown, CardTextMarkup.FillIn(raw));
    }

    [Theory]
    [InlineData("{<<CHARGE_COUNT+1>>@Snowman@Snowmen}", "1 Snowman")]
    [InlineData("{<<CHARGE_COUNT+2>>@Snowman@Snowmen}", "2 Snowmen")]
    [InlineData("{<<CHARGE_COUNT>>@Snowman@Snowmen}", "0 Snowmen")]
    [InlineData("{<<CHARGE_COUNT+2>>} damage and {<<CHARGE_COUNT+1>>@card@cards}", "2 damage and 1 card")]
    [InlineData("{<<CHARGE_COUNT+2>>} damage", "{2} damage")]
    public void FillInPicksTheWordForTheNumber(string raw, string shown)
    {
        Assert.Equal(shown, CardTextMarkup.FillIn(raw));
    }
}
