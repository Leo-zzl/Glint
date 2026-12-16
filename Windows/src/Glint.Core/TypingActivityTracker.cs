namespace Glint.Core;

public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public enum CandidateActivityKind
{
    Observing,
    Changed,
    Dwelling,
}

public readonly record struct CandidateActivity(CandidateActivityKind Kind, ulong Revision);

/// <summary>
/// Tracks whether the focused input-method candidate has stopped changing.
/// Port of GlintCore.TypingActivityTracker; timestamps are monotonic and injected.
/// </summary>
public sealed class TypingActivityTracker
{
    private readonly double _tolerance;
    private (string Text, ScreenRect Rect)? _sample;
    private long _changeTimestamp;
    private int _consecutiveMatches;

    public TypingActivityTracker(double positionTolerance = 2)
    {
        _tolerance = double.IsFinite(positionTolerance) ? Math.Max(0, positionTolerance) : 2;
    }

    public ulong Revision { get; private set; }
    public bool IsDwelling { get; private set; }

    public CandidateActivity Observe(string text, ScreenRect highlightRect, long timestampMs, long dwellMs)
    {
        var next = (text.Trim(), highlightRect);
        if (_sample is not { } sample || !Matches(sample, next))
        {
            return BeginRevision(next, timestampMs);
        }
        _consecutiveMatches++;
        var elapsed = Math.Max(0, timestampMs - _changeTimestamp);
        if (!IsDwelling && _consecutiveMatches >= 2 && elapsed >= dwellMs)
        {
            IsDwelling = true;
            return new(CandidateActivityKind.Dwelling, Revision);
        }
        return new(CandidateActivityKind.Observing, Revision);
    }

    public void Reset()
    {
        if (_sample is not null)
        {
            Revision++;
        }
        _sample = null;
        _changeTimestamp = 0;
        _consecutiveMatches = 0;
        IsDwelling = false;
    }

    public long? MillisecondsUntilDwell(long timestampMs, long dwellMs)
    {
        if (_sample is null || IsDwelling || _consecutiveMatches < 2)
        {
            return null;
        }
        var elapsed = Math.Max(0, timestampMs - _changeTimestamp);
        return elapsed >= dwellMs ? 0 : dwellMs - elapsed;
    }

    private CandidateActivity BeginRevision((string, ScreenRect) sample, long timestamp)
    {
        Revision++;
        _sample = sample;
        _changeTimestamp = timestamp;
        _consecutiveMatches = 1;
        IsDwelling = false;
        return new(CandidateActivityKind.Changed, Revision);
    }

    private bool Matches((string Text, ScreenRect Rect) lhs, (string Text, ScreenRect Rect) rhs) =>
        lhs.Text == rhs.Text
        && Math.Abs(lhs.Rect.X - rhs.Rect.X) <= _tolerance
        && Math.Abs(lhs.Rect.Y - rhs.Rect.Y) <= _tolerance
        && Math.Abs(lhs.Rect.Width - rhs.Rect.Width) <= _tolerance
        && Math.Abs(lhs.Rect.Height - rhs.Rect.Height) <= _tolerance;
}
