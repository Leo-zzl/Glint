namespace Glint.Core;

public interface IDictionaryEngine
{
    Task<TranslationResult?> LookupAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}

public interface ITranslationEngine
{
    bool Supports(TranslationDirection direction);

    Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}

public interface IPartOfSpeechProvider
{
    IReadOnlyList<PartOfSpeech> PartsOfSpeech(string englishWord);
}

/// <summary>Used until a local model runtime is installed: never produces a result.</summary>
public sealed class UnavailableTranslationEngine : ITranslationEngine
{
    public static readonly UnavailableTranslationEngine Instance = new();

    public bool Supports(TranslationDirection direction) => false;

    public Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<TranslationResult?>(null);
}

public static class DictionaryPolicy
{
    public static readonly IReadOnlySet<string> BlockedTerms = new HashSet<string> { "你号" };
}
