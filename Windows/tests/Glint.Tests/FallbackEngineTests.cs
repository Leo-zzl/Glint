using Glint.Core;
using Glint.Inference;
using Xunit;

namespace Glint.Tests;

public class FallbackEngineTests
{
    private sealed class StubEngine(Func<TranslationResult?> answer) : ITranslationEngine
    {
        public int Calls { get; private set; }
        public bool Supports(TranslationDirection direction) => true;
        public Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(answer());
        }
    }

    private static readonly TranslationRequest Request =
        new(new Candidate("今天天气不错", CandidateKind.Sentence), TranslationDirection.ChineseToEnglish);

    [Fact]
    public async Task PrimaryResultIsUsedWithoutTouchingFallback()
    {
        var online = new StubEngine(() => new TranslationResult("online"));
        var local = new StubEngine(() => new TranslationResult("local"));
        var engine = new FallbackTranslationEngine(online, local, TimeSpan.FromSeconds(60));

        Assert.Equal("online", (await engine.TranslateAsync(Request))?.Text);
        Assert.Equal(0, local.Calls);
    }

    [Fact]
    public async Task FailureFallsBackAndSkipsPrimaryDuringCooldown()
    {
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        string? reason = null;
        var online = new StubEngine(() => throw new TranslationEngineException("请求超时（8 秒）"));
        var local = new StubEngine(() => new TranslationResult("local"));
        var engine = new FallbackTranslationEngine(online, local, TimeSpan.FromSeconds(60), r => reason = r, () => now);

        Assert.Equal("local", (await engine.TranslateAsync(Request))?.Text);
        Assert.Equal("请求超时（8 秒）", reason);

        now = now.AddSeconds(30);
        Assert.Equal("local", (await engine.TranslateAsync(Request))?.Text);
        Assert.Equal(1, online.Calls);

        now = now.AddSeconds(31);
        await engine.TranslateAsync(Request);
        Assert.Equal(2, online.Calls);
    }

    [Fact]
    public async Task UnusablePrimaryAnswerTriesFallbackWithoutCooldown()
    {
        var online = new StubEngine(() => null);
        var local = new StubEngine(() => new TranslationResult("local"));
        var engine = new FallbackTranslationEngine(online, local, TimeSpan.FromSeconds(60));

        Assert.Equal("local", (await engine.TranslateAsync(Request))?.Text);
        Assert.False(engine.PrimarySkipped);
    }

    [Fact]
    public async Task BothFailingPropagatesSoNothingIsShown()
    {
        var online = new StubEngine(() => throw new TranslationEngineException("401"));
        var local = new StubEngine(() => throw new TranslationEngineException("无法连接 127.0.0.1"));
        var engine = new FallbackTranslationEngine(online, local, TimeSpan.FromSeconds(60));

        await Assert.ThrowsAsync<TranslationEngineException>(() => engine.TranslateAsync(Request));
    }
}
