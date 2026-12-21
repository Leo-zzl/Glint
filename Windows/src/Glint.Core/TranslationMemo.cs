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
    private readonly Dictionary<string, (Task<TranslationResult?> Task, CancellationToken Token)> _inflight = new();
    // Bumped by Clear(): results of requests started before a settings change are dropped.
    private long _generation;

    public TranslationMemo(int capacity = 512)
    {
        _capacity = Math.Max(1, capacity);
    }

    public static string Key(TranslationRequest request, TranslationMode mode, bool alternatives) =>
        $"{request.Direction.Target.Code()}|{mode}|{(alternatives ? 1 : 0)}|{request.Candidate.Text.Trim()}";

    public Task<TranslationResult?> GetOrAddAsync(string key, Func<Task<TranslationResult?>> factory) =>
        GetOrAddAsync(key, _ => factory(), CancellationToken.None);

    /// <summary>
    /// Returns the cached value or runs <paramref name="factory"/> with the caller's token.
    /// A request that was cancelled by an earlier caller is never handed to a later caller.
    /// </summary>
    public async Task<TranslationResult?> GetOrAddAsync(
        string key,
        Func<CancellationToken, Task<TranslationResult?>> factory,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            Task<TranslationResult?> task;
            bool owned;
            long generation;
            lock (_lock)
            {
                generation = _generation;
                if (_entries.TryGetValue(key, out var node))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    return node.Value.Value;
                }
                if (_inflight.TryGetValue(key, out var running) && !running.Token.IsCancellationRequested && attempt == 0)
                {
                    task = running.Task;
                    owned = false;
                }
                else
                {
                    task = factory(cancellationToken);
                    _inflight[key] = (task, cancellationToken);
                    owned = true;
                }
            }
            try
            {
                var value = await task;
                if (value is not null)
                {
                    // Misses are not cached: a model that was offline or still loading is retried
                    // the next time the same candidate settles.
                    lock (_lock)
                    {
                        if (generation == _generation)
                        {
                            Store(key, value);
                        }
                    }
                }
                return value;
            }
            catch (OperationCanceledException) when (!owned && !cancellationToken.IsCancellationRequested)
            {
                // Another caller cancelled the shared request; run our own.
            }
            finally
            {
                lock (_lock)
                {
                    if (_inflight.TryGetValue(key, out var current) && current.Task == task)
                    {
                        _inflight.Remove(key);
                    }
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _generation++;
            _order.Clear();
            _entries.Clear();
            _inflight.Clear();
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
