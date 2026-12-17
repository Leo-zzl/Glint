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
            _texts = texts.ToList();
            _listChangedAt = now;
            _index = 0;
        }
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
        _index = 0;
    }
}
