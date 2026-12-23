using Glint.Core;
using Xunit;

namespace Glint.Tests;

public class CandidateSessionTests
{
    private static readonly ScreenRect Rect = new(10, 20, 60, 18);

    private static CandidateSession Create(TranslationTarget target = TranslationTarget.English) =>
        new(target, TranslationMode.DictionaryFirst, 100);

    private static CancellationToken Settle(CandidateSession session)
    {
        Assert.Equal(CandidateActivityKind.Changed, session.Observe("你好", Rect, 0));
        Assert.Equal(CandidateActivityKind.Observing, session.Observe("你好", Rect, 99));
        Assert.Equal(CandidateActivityKind.Dwelling, session.Observe("你好", Rect, 100));
        return session.BeginTranslation();
    }

    [Fact]
    public void LanguageSwitchCancelsPendingHudUpdateAndReevaluatesSameCandidate()
    {
        var old = Create();
        var pending = Settle(old);
        old.Invalidate();
        Assert.True(pending.IsCancellationRequested);

        var current = Create(TranslationTarget.Japanese);
        Assert.False(Settle(current).IsCancellationRequested);
        Assert.Equal(CandidateActivityKind.Observing, current.Observe("你好", Rect, 200));
    }

    [Fact]
    public void ReadFinishingAfterPauseCannotStartLiveTranslation()
    {
        var session = Create();
        session.Invalidate();
        Assert.True(Settle(session).IsCancellationRequested);
    }

    [Fact]
    public void CandidateChangeAndFocusLossCancelOnlyThePreviousRequest()
    {
        var session = Create();
        var first = Settle(session);
        Assert.Equal(CandidateActivityKind.Changed, session.Observe("您好", Rect, 120));
        Assert.True(first.IsCancellationRequested);
        Assert.Equal(CandidateActivityKind.Dwelling, session.Observe("您好", Rect, 220));
        var second = session.BeginTranslation();
        Assert.False(second.IsCancellationRequested);
        Assert.True(session.Reset());
        Assert.True(second.IsCancellationRequested);
        Assert.False(session.Reset());
        Assert.False(Settle(session).IsCancellationRequested);
    }

    [Fact]
    public async Task ModelChangeIsolatesLateResultsEvenWhenTheEngineIgnoresCancellation()
    {
        var old = Create();
        var token = Settle(old);
        var slow = new TaskCompletionSource<TranslationResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = old.Memo.GetOrAddAsync("same-key", _ => slow.Task, token);
        old.Invalidate();

        var current = Create();
        var active = Settle(current);
        var answer = new TranslationResult("new");
        Assert.Same(answer, await current.Memo.GetOrAddAsync("same-key", _ => Task.FromResult<TranslationResult?>(answer), active));
        slow.SetResult(new TranslationResult("old"));
        await pending;
        Assert.True(token.IsCancellationRequested);
        Assert.False(active.IsCancellationRequested);
        Assert.Same(answer, await current.Memo.GetOrAddAsync("same-key", () => throw new InvalidOperationException()));
    }
}
