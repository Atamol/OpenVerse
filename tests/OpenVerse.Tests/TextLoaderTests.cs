using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

public class TextLoaderTests
{
    private static readonly string CardNameJsonPath =
        Path.Combine(AppContext.BaseDirectory, "assets", "text_loader_cardnametext.json");

    private static readonly string SkillDescJsonPath =
        Path.Combine(AppContext.BaseDirectory, "assets", "text_loader_skilldesctext.json");

    [Fact]
    public void ConstructorThrowsWhenCardNameFileMissing()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new TextLoader("does-not-exist.json", SkillDescJsonPath, "Jpn"));
    }

    [Fact]
    public void ConstructorThrowsWhenSkillDescFileMissing()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new TextLoader(CardNameJsonPath, "does-not-exist.json", "Jpn"));
    }

    [Fact]
    public void ConstructorThrowsWhenLangMissingFromEitherFile()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Klingon"));
    }

    [Fact]
    public void LangIsTheRequestedLanguageKey()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        Assert.Equal("Jpn", loader.Lang);
    }

    [Fact]
    public void Id2NameKeepsMarkupForGuiRendering()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        Assert.Equal("[rub<てすと>]試験[/rub]の戦士", loader.Id2Name[900000001]);
        Assert.Equal("呼応の使い魔", loader.Id2Name[900000002]);
        Assert.Equal("無関係カード", loader.Id2Name[900000003]);
    }

    [Fact]
    public void Id2NameSwitchesWithLang()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Eng");

        Assert.Equal("Test Warrior", loader.Id2Name[900000001]);
    }

    [Fact]
    public void RawName2IdIsTheMarkupStrippedReverseOfId2Name()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        Assert.Equal(900000001, loader.RawName2Id["試験の戦士"]);
        Assert.Equal(900000002, loader.RawName2Id["呼応の使い魔"]);
        Assert.Equal(900000003, loader.RawName2Id["無関係カード"]);
    }

    [Fact]
    public void Id2DescLabelsBaseAndEvolvedHalvesForEvolvingCards()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var desc = loader.Id2Desc[900000001];
        Assert.Equal(
            "進化前\n\n[u][ffcd45]呼応の使い魔[-][/u]を1体出す。[u][ffcd45]秘伝の力[-][/u]を得る。\n---\n進化後\n\n進化後の試験効果。",
            desc);
    }

    [Fact]
    public void Id2DescIsUnlabelledForNonEvolvingCards()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        Assert.Equal("特に効果は無い。", loader.Id2Desc[900000003]);
    }

    [Fact]
    public void Id2RawFullDescIsMarkupStrippedWithNoEvolutionLabels()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000003];
        Assert.Equal("無関係カード 特に効果は無い。", raw);
        Assert.DoesNotContain("進化前", loader.Id2RawFullDesc[900000001]);
        Assert.DoesNotContain("[u]", loader.Id2RawFullDesc[900000001]);
    }

    [Fact]
    public void Id2RawFullDescRecursivelyFollowsCardReferences()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000001];
        Assert.Contains("試験の戦士", raw);
        Assert.Contains("呼応の使い魔", raw);
        Assert.Contains("共鳴する", raw);
    }

    [Fact]
    public void Id2RawFullDescSkipsUnresolvableReferencesWithoutThrowing()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000001];
        Assert.Equal(1, raw.Split("秘伝の力").Length - 1);
    }

    [Fact]
    public void Id2RawFullDescCycleProtectionStopsAtTheOriginCard()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000001];
        Assert.Equal(1, raw.Split("共鳴する").Length - 1);
    }

    [Fact]
    public void Id2DescKeepsTheSameAsBeforeEvolutionFillerForDisplay()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        Assert.Contains("進化前と同じ能力。", loader.Id2Desc[900000004]);
    }

    [Fact]
    public void Id2RawFullDescExcludesTheSameAsBeforeEvolutionFiller()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000004];
        Assert.DoesNotContain("進化前と同じ能力。", raw);
        Assert.Contains("自分の場にカードを1枚出す。", raw);
    }

    [Fact]
    public void Id2RawFullDescExcludesTheFanfareExcludedEvolutionFillerToo()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000005];
        Assert.DoesNotContain("進化前と同じ能力", raw);
        Assert.Contains("カードを1枚引く", raw);
    }

    [Fact]
    public void Id2RawFullDescExcludesTheEvolutionFillerInEnglishToo()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Eng");

        var plainRaw = loader.Id2RawFullDesc[900000004];
        Assert.DoesNotContain("Same as the unevolved form", plainRaw);
        Assert.Contains("Put a card into play", plainRaw);

        var fanfareRaw = loader.Id2RawFullDesc[900000005];
        Assert.DoesNotContain("Same as the unevolved form", fanfareRaw);
        Assert.Contains("Draw a card", fanfareRaw);
    }

    // On some reskinned cards the filler is followed by "※このカードは「X」として扱う。", which has to stay searchable
    [Fact]
    public void Id2RawFullDescStripsOnlyTheFillerPrefixAndKeepsTrailingRealText()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var raw = loader.Id2RawFullDesc[900000006];
        Assert.DoesNotContain("進化前と同じ能力", raw);
        Assert.Contains("「テストの再臨」として扱う", raw);
        Assert.Contains("トークンを1体出す", raw);
    }

    [Fact]
    public void Id2DescKeepsBothTheFillerAndTheTrailingAnnotationForDisplay()
    {
        var loader = new TextLoader(CardNameJsonPath, SkillDescJsonPath, "Jpn");

        var desc = loader.Id2Desc[900000006];
        Assert.Contains("進化前と同じ能力。", desc);
        Assert.Contains("[c8c8b0ff]※このカードは「テストの再臨」として扱う。[-]", desc);
    }
}
