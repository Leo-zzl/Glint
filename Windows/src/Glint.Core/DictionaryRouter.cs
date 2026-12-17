namespace Glint.Core;

public enum DictionaryRouteRole
{
    /// <summary>Trusted sources are merged; a match prevents all fallback lookups.</summary>
    Authoritative,

    /// <summary>Sources are tried by priority until one returns a result.</summary>
    Fallback,
}

public sealed record DictionaryRoute(
    string Id,
    int Priority,
    DictionaryRouteRole Role,
    IDictionaryEngine Engine,
    IReadOnlySet<TranslationDirection>? Directions = null)
{
    public bool Serves(TranslationDirection direction) =>
        Directions is null ? direction == TranslationDirection.ChineseToEnglish : Directions.Contains(direction);
}

/// <summary>Port of GlintCore.DictionaryRouter.</summary>
public sealed class DictionaryRouter : IDictionaryEngine
{
    private readonly IReadOnlyList<DictionaryRoute> _routes;
    private readonly IReadOnlySet<string> _blocked;

    public DictionaryRouter(IEnumerable<DictionaryRoute> routes, IReadOnlySet<string>? blocked = null)
    {
        _routes = routes.OrderBy(r => r.Priority).ToList();
        _blocked = blocked ?? DictionaryPolicy.BlockedTerms;
    }

    public async Task<TranslationResult?> LookupAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var text = request.Candidate.Text.Trim();
        if (_blocked.Contains(text))
        {
            return null;
        }

        var options = new List<TranslationOption>();
        foreach (var route in _routes.Where(r => r.Role == DictionaryRouteRole.Authoritative && r.Serves(request.Direction)))
        {
            if (cancellationToken.IsCancellationRequested) return null;
            options.AddRange(await RouteOptionsAsync(route, request, cancellationToken));
        }
        if (options.Count > 0)
        {
            return new TranslationResult(options);
        }

        foreach (var route in _routes.Where(r => r.Role == DictionaryRouteRole.Fallback && r.Serves(request.Direction)))
        {
            if (cancellationToken.IsCancellationRequested) return null;
            var fallback = await RouteOptionsAsync(route, request, cancellationToken);
            if (fallback.Count > 0)
            {
                return new TranslationResult(fallback);
            }
        }
        return null;
    }

    private static async Task<List<TranslationOption>> RouteOptionsAsync(
        DictionaryRoute route,
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        TranslationResult? result;
        try
        {
            result = await route.Engine.LookupAsync(request, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        if (result is null)
        {
            return [];
        }
        var routeBoost = Math.Max(0, 0.2 - route.Priority * 0.02);
        var list = new List<TranslationOption>();
        foreach (var option in result.Options)
        {
            var surfaces = DictionarySurface.Split(option.Text).Where(DictionarySurface.IsDisplayable).ToList();
            var parts = surfaces.Count == 1 ? option.PartsOfSpeech : [];
            for (var index = 0; index < surfaces.Count; index++)
            {
                var surface = surfaces[index];
                list.Add(new TranslationOption(
                    surface,
                    option.Score + routeBoost - DictionarySurface.Penalty(surface) - index * 0.01,
                    parts));
            }
        }
        return list;
    }
}
