namespace Glint.Core;

/// <summary>
/// Decides which candidate is highlighted when the IME does not expose a live
/// selection state (Windows 11 Microsoft Pinyin raises ElementSelected events but its
/// items carry no readable IsSelected). Rules, in order:
///  1. A live selection reported by the IME wins.
///  2. A selection event newer than the current candidate list wins.
///  3. A new candidate list (typing more pinyin, paging) starts at its first item,
///     which is how every IME highlights a fresh list.
///  4. Otherwise the previous decision stands (nothing changed).
/// Timestamps are monotonic milliseconds supplied by the caller.
/// </summary>
public sealed class CandidateSelectionResolver
{
    private IReadOnlyList<string> _texts = [];
    private long _listChangedAt = long.MinValue;
    private long _lastObservedAt = long.MinValue;
    private int _index;

    public int Resolve(
        IReadOnlyList<string> texts,
        int? liveSelectedIndex,
        int? lastEventIndex,
        long lastEventTime,
        long now)
    {
        if (texts.Count == 0)
        {
            Reset();
            return -1;
        }
        if (!_texts.SequenceEqual(texts))
        {
            // The list changed at some point after the previous observation, not "now":
            // an event raised between the two polls may already describe the new list.
            // On the first observation of a session every event qualifies (events are
            // cleared when a new candidate session opens).
            _texts = texts.ToList();
            _listChangedAt = _lastObservedAt;
            _index = 0;
        }
        _lastObservedAt = now;
        if (liveSelectedIndex is { } live && live >= 0 && live < texts.Count)
        {
            _index = live;
            return _index;
        }
        if (lastEventIndex is { } evt && evt >= 0 && evt < texts.Count && lastEventTime >= _listChangedAt)
        {
            _index = evt;
        }
        return Math.Clamp(_index, 0, texts.Count - 1);
    }

    public void Reset()
    {
        _texts = [];
        _listChangedAt = long.MinValue;
        _lastObservedAt = long.MinValue;
        _index = 0;
    }
}
