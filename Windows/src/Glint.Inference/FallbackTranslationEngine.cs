using Glint.Core;

namespace Glint.Inference;

/// <summary>
/// Tries the primary engine (an online API) and falls back to a second one (local Ollama)
/// when it fails or times out. After a failure the primary is skipped for a cool-down, so
/// every candidate does not wait for another timeout. If both fail, the miss propagates
/// and the translation is simply not shown.
/// </summary>
public sealed class FallbackTranslationEngine : ITranslationEngine, IDisposable
{
    private readonly ITranslationEngine _primary;
    private readonly ITranslationEngine _fallback;
    private readonly TimeSpan _cooldown;
    private readonly Func<DateTime> _clock;
    private readonly Action<string>? _primaryFailed;
    private long _skipPrimaryUntilTicks;

    public FallbackTranslationEngine(
        ITranslationEngine primary,
        ITranslationEngine fallback,
        TimeSpan cooldown,
        Action<string>? primaryFailed = null,
        Func<DateTime>? clock = null)
    {
        _primary = primary;
        _fallback = fallback;
        _cooldown = cooldown;
        _primaryFailed = primaryFailed;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public ITranslationEngine Primary => _primary;
    public ITranslationEngine Fallback => _fallback;

    /// <summary>True when the most recent successful answer came from the fallback.</summary>
    public bool LastUsedFallback { get; private set; }

    public bool PrimarySkipped => _clock().Ticks < Interlocked.Read(ref _skipPrimaryUntilTicks);

    public bool Supports(TranslationDirection direction) => _primary.Supports(direction) || _fallback.Supports(direction);

    public async Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        if (!PrimarySkipped)
        {
            try
            {
                var result = await _primary.TranslateAsync(request, cancellationToken);
                if (result is { Options.Count: > 0 })
                {
                    LastUsedFallback = false;
                    return result;
                }
            }
            catch (TranslationEngineException error)
            {
                Interlocked.Exchange(ref _skipPrimaryUntilTicks, (_clock() + _cooldown).Ticks);
                _primaryFailed?.Invoke(error.Message);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var answer = await _fallback.TranslateAsync(request, cancellationToken);
        if (answer is not null)
        {
            LastUsedFallback = true;
        }
        return answer;
    }

    public void Dispose()
    {
        (_primary as IDisposable)?.Dispose();
        (_fallback as IDisposable)?.Dispose();
    }
}
