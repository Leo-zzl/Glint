using Glint.Core;
using Xunit;

namespace Glint.Tests;

public class CoreTests
{
    [Theory]
    [InlineData("你", CandidateKind.Word)]
    [InlineData("你好", CandidateKind.Phrase)]
    [InlineData("你好吗", CandidateKind.Sentence)]
    [InlineData("今天天气很好", CandidateKind.Sentence)]
    [InlineData("  ", CandidateKind.Unknown)]
    public void ClassifiesCandidates(string text, CandidateKind expected) =>
        Assert.Equal(expected, CandidateClassifier.Classify(text));

    [Theory]
    [InlineData("to run", "run")]
    [InlineData("hello (greeting)", "hello")]
    [InlineData("see 你好", null)]
    [InlineData("variant of xyz", null)]
    [InlineData("U.S.", "U.S.")]
    [InlineData("fine.", "fine")]
    [InlineData("  \"quoted\"  ", "quoted")]
    public void NormalizesSurfaces(string input, string? expected) =>
        Assert.Equal(expected, DictionarySurface.Normalize(input));

    [Fact]
    public void RejectsExplanatoryGlosses()
    {
        Assert.False(DictionarySurface.IsDisplayable("person who sells fish"));
        Assert.False(DictionarySurface.IsDisplayable("Beijing, capital of China"));
        Assert.True(DictionarySurface.IsDisplayable("hello"));
    }

    [Fact]
    public void ResultMergesDuplicatesAndSorts()
    {
        var result = new TranslationResult([
            new TranslationOption("Hello", 0.5, [PartOfSpeech.Noun]),
            new TranslationOption("hi", 0.9),
            new TranslationOption("hello!", 0.4, [PartOfSpeech.Interjection]),
        ]);
        Assert.Equal(["hi", "Hello"], result.Options.Select(o => o.Text));
        Assert.Equal([PartOfSpeech.Noun, PartOfSpeech.Interjection], result.Options[1].PartsOfSpeech);
        Assert.Equal("hi · Hello", result.DisplayText);
    }

    [Fact]
    public void TrackerDwellsAfterStableSamples()
    {
        var tracker = new TypingActivityTracker();
        var rect = new ScreenRect(10, 10, 40, 20);
        Assert.Equal(CandidateActivityKind.Changed, tracker.Observe("你好", rect, 0, 100).Kind);
        Assert.Equal(CandidateActivityKind.Observing, tracker.Observe("你好", rect, 50, 100).Kind);
        var dwell = tracker.Observe("你好", rect with { X = 11 }, 120, 100);
        Assert.Equal(CandidateActivityKind.Dwelling, dwell.Kind);
        Assert.Equal(CandidateActivityKind.Changed, tracker.Observe("你们", rect, 130, 100).Kind);
        Assert.Equal(2UL, tracker.Revision);
    }

    private sealed class FixedEngine(TranslationResult? result) : ITranslationEngine, IDictionaryEngine
    {
        public bool Supports(TranslationDirection direction) => true;
        public Task<TranslationResult?> TranslateAsync(TranslationRequest r, CancellationToken c = default) => Task.FromResult(result);
        public Task<TranslationResult?> LookupAsync(TranslationRequest r, CancellationToken c = default) => Task.FromResult(result);
    }

    [Fact]
    public async Task SmartFusionRewardsConsensus()
    {
        var model = new FixedEngine(new TranslationResult([new TranslationOption("hi", 1), new TranslationOption("hello", 0.9)]));
        var dict = new FixedEngine(new TranslationResult([new TranslationOption("hello", 1), new TranslationOption("how do you do", 0.9)]));
        var router = new SmartRouter(dict, model);
        var request = new TranslationRequest(new Candidate("你好", CandidateKind.Phrase), TranslationDirection.ChineseToEnglish);
        var result = await router.RouteAsync(request, TranslationMode.SmartFusion);
        Assert.Equal("hello", result!.Options[0].Text);
    }

    [Fact]
    public async Task MemoCoalescesConcurrentRequests()
    {
        var memo = new TranslationMemo(2);
        var calls = 0;
        var gate = new TaskCompletionSource<TranslationResult?>();
        Task<TranslationResult?> Factory() { Interlocked.Increment(ref calls); return gate.Task; }
        var a = memo.GetOrAddAsync("k", Factory);
        var b = memo.GetOrAddAsync("k", Factory);
        gate.SetResult(new TranslationResult("x"));
        Assert.Equal("x", (await a)!.Text);
        Assert.Equal("x", (await b)!.Text);
        Assert.Equal("x", (await memo.GetOrAddAsync("k", Factory))!.Text);
        Assert.Equal(1, calls);
    }
}
