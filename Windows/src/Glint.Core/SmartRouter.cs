namespace Glint.Core;

/// <summary>Combines dictionary and model results. Port of GlintCore.SmartRouter.</summary>
public sealed class SmartRouter
{
    private const double ModelRankWeight = 0.55;
    private const double DictionaryRankWeight = 0.60;
    private const double ConsensusBonus = 0.35;

    private readonly IDictionaryEngine _dictionary;
    private readonly ITranslationEngine _translation;
    private readonly IPartOfSpeechProvider? _partOfSpeech;

    public SmartRouter(IDictionaryEngine dictionary, ITranslationEngine translation, IPartOfSpeechProvider? partOfSpeech = null)
    {
        _dictionary = dictionary;
        _translation = translation;
        _partOfSpeech = partOfSpeech;
    }

    public async Task<TranslationResult?> RouteAsync(
        TranslationRequest request,
        TranslationMode mode = TranslationMode.DictionaryFirst,
        bool includesAlternatives = true,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Candidate.Text))
        {
            return null;
        }
        if (!request.Direction.Target.SupportsDictionaryRouting())
        {
            return await _translation.TranslateAsync(request, cancellationToken);
        }
        var routed = await RouteWithoutPartOfSpeechAsync(request, mode, includesAlternatives, cancellationToken);
        return EnrichPartsOfSpeech(routed, request.Direction);
    }

    private async Task<TranslationResult?> TryModelAsync(TranslationRequest request, CancellationToken ct)
    {
        try
        {
            return await _translation.TranslateAsync(request, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<TranslationResult?> TryDictionaryAsync(TranslationRequest request, CancellationToken ct)
    {
        try
        {
            return await _dictionary.LookupAsync(request, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool HasOptions(TranslationResult? result) => result is { Options.Count: > 0 };

    private async Task<TranslationResult?> RouteWithoutPartOfSpeechAsync(
        TranslationRequest request,
        TranslationMode mode,
        bool includesAlternatives,
        CancellationToken ct)
    {
        var candidate = request.Candidate;
        switch (mode)
        {
            case TranslationMode.SmartFusion:
            {
                if (candidate.Kind == CandidateKind.Sentence)
                {
                    var sentence = await TryModelAsync(request, ct);
                    if (HasOptions(sentence)) return sentence;
                    ct.ThrowIfCancellationRequested();
                    return await TryDictionaryAsync(request, ct);
                }
                var modelTask = TryModelAsync(request, ct);
                var dictionaryTask = TryDictionaryAsync(request, ct);
                var model = await modelTask;
                var dictionary = await dictionaryTask;
                ct.ThrowIfCancellationRequested();
                if (HasOptions(model) && HasOptions(dictionary))
                {
                    return SmartMerged(model!, dictionary!);
                }
                return HasOptions(model) ? model : dictionary;
            }
            case TranslationMode.DictionaryFirst:
            {
                if (candidate.Kind == CandidateKind.Sentence)
                {
                    var sentence = await TryModelAsync(request, ct);
                    if (HasOptions(sentence)) return sentence;
                }
                ct.ThrowIfCancellationRequested();
                var dictionary = await TryDictionaryAsync(request, ct);
                if (dictionary is not null) return dictionary;
                ct.ThrowIfCancellationRequested();
                return await _translation.TranslateAsync(request, ct);
            }
            default:
            {
                var model = await TryModelAsync(request, ct);
                if (HasOptions(model))
                {
                    if (!includesAlternatives || candidate.Kind == CandidateKind.Sentence)
                    {
                        return model;
                    }
                    var dictionaryAlternatives = await TryDictionaryAsync(request, ct);
                    return HasOptions(dictionaryAlternatives)
                        ? ModelFirstMerged(model!, dictionaryAlternatives!)
                        : model;
                }
                ct.ThrowIfCancellationRequested();
                return await TryDictionaryAsync(request, ct);
            }
        }
    }

    private TranslationResult? EnrichPartsOfSpeech(TranslationResult? result, TranslationDirection direction)
    {
        if (!direction.Target.SupportsPartsOfSpeech() || result is null || _partOfSpeech is null)
        {
            return result;
        }
        var enriched = result.Options.Select(option =>
        {
            if (PartOfSpeechExtensions.SingleEnglishWordKey(option.Text) is null)
            {
                return option;
            }
            var resolved = _partOfSpeech.PartsOfSpeech(option.Text);
            return resolved.Count == 0
                ? option
                : new TranslationOption(option.Text, option.Score, option.PartsOfSpeech.Concat(resolved));
        });
        return new TranslationResult(enriched.ToList());
    }

    private static TranslationResult ModelFirstMerged(TranslationResult model, TranslationResult dictionary)
    {
        if (model.Options.Count == 0)
        {
            return dictionary;
        }
        var first = model.Options[^1].Score - 0.0001;
        var dictionaryOptions = dictionary.Options.Select((option, index) =>
            new TranslationOption(option.Text, first - index * 0.000001, option.PartsOfSpeech));
        return new TranslationResult(model.Options.Concat(dictionaryOptions).ToList());
    }

    private static TranslationResult SmartMerged(TranslationResult model, TranslationResult dictionary)
    {
        var metadata = new Dictionary<string, (int Rank, IReadOnlyList<PartOfSpeech> Parts)>();
        for (var index = 0; index < dictionary.Options.Count; index++)
        {
            var option = dictionary.Options[index];
            if (SurfaceKey(option.Text) is { } key && !metadata.ContainsKey(key))
            {
                metadata[key] = (index, option.PartsOfSpeech);
            }
        }
        var modelKeys = model.Options.Select(o => SurfaceKey(o.Text)).Where(k => k is not null).ToHashSet();
        var options = new List<TranslationOption>();
        for (var index = 0; index < model.Options.Count; index++)
        {
            var option = model.Options[index];
            var key = SurfaceKey(option.Text);
            (int Rank, IReadOnlyList<PartOfSpeech> Parts)? entry =
                key is not null && metadata.TryGetValue(key, out var found) ? found : null;
            var modelSignal = ModelRankWeight / (index + 1);
            var dictionarySignal = entry is null ? 0 : DictionaryRankWeight / (entry.Value.Rank + 1);
            var consensus = entry is null ? 0 : ConsensusBonus;
            options.Add(new TranslationOption(
                option.Text,
                modelSignal + dictionarySignal + consensus,
                PartOfSpeechExtensions.Normalized((entry?.Parts ?? []).Concat(option.PartsOfSpeech))));
        }
        for (var index = 0; index < dictionary.Options.Count; index++)
        {
            var option = dictionary.Options[index];
            if (SurfaceKey(option.Text) is { } key && modelKeys.Contains(key))
            {
                continue;
            }
            options.Add(new TranslationOption(option.Text, DictionaryRankWeight / (index + 1), option.PartsOfSpeech));
        }
        return new TranslationResult(options);
    }

    private static string? SurfaceKey(string text) => DictionarySurface.Normalize(text)?.ToLowerInvariant();
}
