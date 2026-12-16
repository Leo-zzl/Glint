using Glint.Core;
using Xunit;

namespace Glint.Tests;

/// <summary>Expectations ported from Packages/GlintDictionary/Tests/CedictDictionaryTests.swift.</summary>
public class DictionaryParityTests(DictionaryFixture fixture) : IClassFixture<DictionaryFixture>
{
    private async Task<TranslationResult?> Lookup(string text) =>
        await fixture.Dictionaries.Router.LookupAsync(
            new TranslationRequest(new Candidate(text, CandidateKind.Word), TranslationDirection.ChineseToEnglish));

    private async Task<IReadOnlyList<string>> Texts(string text) =>
        (await Lookup(text))?.Options.Select(o => o.Text).ToList() ?? [];

    [Theory]
    [InlineData("设计", "design")]
    [InlineData("程序", "program")]
    [InlineData("中文", "Chinese")]
    [InlineData("北京", "Beijing")]
    [InlineData("伦敦", "London")]
    [InlineData("用户", "user")]
    [InlineData("重要", "important")]
    [InlineData("需要", "need")]
    public async Task PrimaryResultMatchesMac(string term, string expected) =>
        Assert.Equal(expected, (await Lookup(term))?.Text);

    [Fact]
    public async Task MultipleSensesAreRanked()
    {
        foreach (var word in new[] { "设计", "程序", "运行", "复杂", "结构", "处理" })
        {
            Assert.True((await Texts(word)).Count > 1, word);
        }
        Assert.Contains("plan", (await Lookup("设计"))!.DisplayText);
        Assert.Contains("run", await Texts("运行"));
        Assert.Contains("complex", await Texts("复杂"));
        Assert.Contains("complicated", await Texts("复杂"));
    }

    [Fact]
    public async Task FiltersPlaceDefinitionsAndKeepsCompactCommas()
    {
        Assert.DoesNotContain(await Texts("北京"), t => t.Contains("capital of the People's Republic"));
        var washington = await Texts("华盛顿");
        Assert.Contains("Washington, D.C.", washington);
        Assert.DoesNotContain(washington, t => t.Contains("first US president") || t == "Washington, US State");
        Assert.Contains("one China, one Taiwan", await Texts("一中一台"));
        var surly = await Texts("倔头");
        Assert.Contains("surly, irascible person", surly);
        Assert.DoesNotContain("surly", surly);
    }

    [Fact]
    public async Task TaggedSynonymsIncludedUntaggedSuppressed()
    {
        Assert.Contains("lexicon", await Texts("词典"));
        Assert.Contains("children", await Texts("孩子"));
        Assert.DoesNotContain("dick", await Texts("词典"));
        Assert.DoesNotContain(await Texts("世界"), t => t is "extremely" or "super");
        Assert.DoesNotContain("homerun", await Texts("孩子"));
        Assert.DoesNotContain(await Texts("音乐"), t => t is "tonic" or "blaring");
    }

    [Fact]
    public async Task UnknownTermIsLeftForModel() => Assert.Null(await Lookup("颗粒度"));
}
