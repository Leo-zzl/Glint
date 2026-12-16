namespace Glint.Core;

/// <summary>
/// In-memory exact-match LRU cache with in-flight request coalescing.
/// Nothing is persisted to disk (privacy rule: no input history).
/// </summary>
public sealed class TranslationMemo
{
    private readonly int _capacity;
    private readonly object _lock = new();
    private readonly LinkedList<(string Key, TranslationResult? Value)> _order = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, TranslationResult? Value)>> _entries = new();
    private readonly Dictionary<string, Task<TranslationResult?>> _inflight = new();

    public TranslationMemo(int capacity = 512)
    {
        _capacity = Math.Max(1, capacity);
    }

    public static string Key(TranslationRequest request, TranslationMode mode, bool alternatives) =>
        $"{request.Direction.Target.Code()}|{mode}|{(alternatives ? 1 : 0)}|{request.Candidate.Text.Trim()}";

    public async Task<TranslationResult?> GetOrAddAsync(string key, Func<Task<TranslationResult?>> factory)
    {
        Task<TranslationResult?> task;
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Value;
            }
            if (!_inflight.TryGetValue(key, out task!))
            {
                task = factory();
                _inflight[key] = task;
            }
        }
        try
        {
            var value = await task;
            lock (_lock)
            {
                Store(key, value);
            }
            return value;
        }
        finally
        {
            lock (_lock)
            {
                if (_inflight.TryGetValue(key, out var current) && current == task)
                {
                    _inflight.Remove(key);
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _order.Clear();
            _entries.Clear();
        }
    }

    private void Store(string key, TranslationResult? value)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            _order.Remove(existing);
        }
        var node = _order.AddFirst((key, value));
        _entries[key] = node;
        while (_entries.Count > _capacity && _order.Last is { } last)
        {
            _order.RemoveLast();
            _entries.Remove(last.Value.Key);
        }
    }
}
