using Glint.Core;
using Glint.Dictionary;
using Xunit;
using Xunit.Abstractions;

namespace Glint.Tests;

public sealed class DictionaryFixture : IDisposable
{
    public DictionaryFixture()
    {
        var roots = BundledDictionaries.SearchRoots(AppContext.BaseDirectory).ToList();
        CedictPath = BundledDictionaries.Locate(roots, "dict-cedict", "cedict.sqlite3");
        EcdictPath = BundledDictionaries.Locate(roots, "dict-ecdict", "ecdict_rank.sqlite3");
        Dictionaries = BundledDictionaries.Load(CedictPath, EcdictPath);
    }

    public string? CedictPath { get; }
    public string? EcdictPath { get; }
    public BundledDictionaries Dictionaries { get; }

    public void Dispose() => Dictionaries.Dispose();
}

public class DictionaryTests(DictionaryFixture fixture, ITestOutputHelper output) : IClassFixture<DictionaryFixture>
{
    private async Task<TranslationResult?> Route(string text, TranslationMode mode = TranslationMode.DictionaryFirst)
    {
        var router = new SmartRouter(fixture.Dictionaries.Router, UnavailableTranslationEngine.Instance, fixture.Dictionaries.PartOfSpeech);
        var request = new TranslationRequest(new Candidate(text, CandidateClassifier.Classify(text)), TranslationDirection.ChineseToEnglish);
        var result = await router.RouteAsync(request, mode);
        output.WriteLine($"{text} => {string.Join(" | ", result?.Options.Take(6).Select(o => $"{o.Text} {string.Join(',', o.PartsOfSpeech.Select(p => p.Abbreviation()))} ({o.Score:F3})") ?? [])}");
        return result;
    }

    [Fact]
    public void FindsBundledDatabases()
    {
        Assert.NotNull(fixture.CedictPath);
        Assert.NotNull(fixture.EcdictPath);
    }

    [Theory]
    [InlineData("你好", "hello")]
    [InlineData("苹果", "apple")]
    [InlineData("学习", "study")]
    [InlineData("电脑", "computer")]
    public async Task TranslatesCommonWords(string text, string expected)
    {
        var result = await Route(text);
        Assert.NotNull(result);
        Assert.Contains(result!.Options.Take(3), o => o.Text.Equals(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AttachesPartsOfSpeechToSingleWords()
    {
        var result = await Route("苹果");
        Assert.Contains(result!.Options, o => o.Text.Equals("apple", StringComparison.OrdinalIgnoreCase) && o.PartsOfSpeech.Contains(PartOfSpeech.Noun));
    }

    [Fact]
    public async Task BlockedTermsReturnNothing() => Assert.Null(await Route("你号"));
}
