using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

public class CardLinksTests
{
    private static CardLinks Links(string lang = "Jpn", string keywords = "card_links_keywords.json") => new(
        new TextLoader(Asset("text_loader_cardnametext.json"), Asset("text_loader_skilldesctext.json"), lang),
        Asset(keywords), Asset("card_links_base_forms.json"));

    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", name);

    [Fact]
    public void AKeywordOpensItsFirstExplanation()
    {
        var link = Links().Find("秘伝の力")!;

        Assert.Equal("秘伝の力", link.Title);
        Assert.Equal("[u][ffcd45]奥義[-][/u]の働きを強くする。", link.Text);
        Assert.Empty(link.CardIds);
    }

    [Fact]
    public void AnotherFormOpensTheSameExplanation() =>
        Assert.Equal("秘伝の力", Links().Find("秘伝の力を持つ")?.Title);

    [Fact]
    public void KeywordsAreFoundInAnyCase() =>
        Assert.Equal("Secret Power", Links("Eng").Find("secret power")?.Title);

    [Fact]
    public void AKeywordThatStandsForCardsOpensEachOfThemOnce()
    {
        var link = Links().Find("試験の仲間")!;

        Assert.Equal([900000002, 900000003], link.CardIds);
        Assert.Empty(link.Text);
    }

    [Fact]
    public void ACardOpensByItsName() =>
        Assert.Equal([900000001], Links().Find("試験の戦士")!.CardIds);

    [Theory]
    [InlineData("無い言葉")]
    [InlineData("説明の無い題")]
    [InlineData("秘伝")]
    public void WordsWithNothingToShowAreNotLinks(string word) => Assert.Null(Links().Find(word));

    [Theory]
    [InlineData("秘伝の力", true)]
    [InlineData("秘伝の力を持つ", true)]
    [InlineData("試験の仲間", false)]
    [InlineData("呼応の使い魔", false)]
    [InlineData("無い言葉", false)]
    public void OnlyWhatTheClientExplainsIsAnAbility(string word, bool expected) =>
        Assert.Equal(expected, Links().IsAbility(word));

    [Fact]
    public void CardsStillOpenWhenTheClientHasNoKeywordTable()
    {
        var links = Links(keywords: "does-not-exist.json");

        Assert.Equal([900000002], links.Find("呼応の使い魔")!.CardIds);
        Assert.Null(links.Find("秘伝の力"));
        Assert.True(links.IsAbility("秘伝の力"));
    }
}
