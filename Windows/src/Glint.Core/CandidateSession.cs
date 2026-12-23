namespace Glint.Core;

/// <summary>
/// One translation configuration. Only the polling thread changes the candidate.
/// The UI can invalidate the whole session, even while a candidate read is blocked.
/// </summary>
public sealed class CandidateSession(TranslationTarget target, TranslationMode mode, int dwellMilliseconds)
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TypingActivityTracker _tracker = new();
    private CancellationTokenSource? _translation;
    private bool _hasCandidate;

    public TranslationTarget Target { get; } = target;
    public TranslationMode Mode { get; } = mode;
    public TranslationMemo Memo { get; } = new();
    public bool IsInvalidated => _lifetime.IsCancellationRequested;
    public bool IsDwelling => _tracker.IsDwelling;

    public void Invalidate() => _lifetime.Cancel();

    public CandidateActivityKind Observe(string text, ScreenRect rect, long now)
    {
        var activity = _tracker.Observe(text, rect, now, dwellMilliseconds);
        if (activity.Kind == CandidateActivityKind.Changed)
        {
            CancelTranslation();
            _hasCandidate = true;
        }
        return activity.Kind;
    }

    public long? MillisecondsUntilDwell(long now) => _tracker.MillisecondsUntilDwell(now, dwellMilliseconds);

    public CancellationToken BeginTranslation()
    {
        CancelTranslation();
        _translation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        return _translation.Token;
    }

    public bool Reset()
    {
        if (!_hasCandidate)
        {
            return false;
        }
        CancelTranslation();
        _tracker.Reset();
        _hasCandidate = false;
        return true;
    }

    private void CancelTranslation()
    {
        _translation?.Cancel();
        _translation?.Dispose();
        _translation = null;
    }
}
