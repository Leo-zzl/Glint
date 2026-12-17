using Glint.Core;
using Microsoft.Data.Sqlite;

namespace Glint.Dictionary;

/// <summary>CC-CEDICT lookups with ECDICT frequency ranking. Port of CedictDictionary.swift.</summary>
public sealed class CedictDictionary : IDictionaryEngine, IDisposable
{
    private sealed record Sense(string Gloss, int LineOrder, int SenseOrder);

    private readonly SqliteConnection _connection;
    private readonly SqliteCommand _senses;
    private readonly EcdictRanker? _ranker;
    private readonly object _lock = new();

    public CedictDictionary(string databasePath, EcdictRanker? ranker = null)
    {
        _ranker = ranker;
        _connection = SqliteHelpers.OpenReadOnly(databasePath);
        _senses = _connection.CreateCommand();
        _senses.CommandText = """
            SELECT senses.gloss, terms.entry_id, senses.sense_order
            FROM terms
            JOIN senses ON senses.entry_id = terms.entry_id
            WHERE terms.term = $term
            ORDER BY terms.entry_id, senses.sense_order
            LIMIT 64
            """;
        _senses.Parameters.Add("$term", SqliteType.Text);
        _senses.Prepare();
    }

    public Task<TranslationResult?> LookupAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var text = request.Candidate.Text.Trim();
        if (text.Length == 0 || DictionaryPolicy.BlockedTerms.Contains(text))
        {
            return Task.FromResult<TranslationResult?>(null);
        }
        var senses = QuerySenses(text);
        if (senses.Count == 0)
        {
            return Task.FromResult<TranslationResult?>(null);
        }
        var options = RankedSenseOptions(text, senses);
        return Task.FromResult(options.Count == 0 ? null : new TranslationResult(options));
    }

    private List<Sense> QuerySenses(string text)
    {
        lock (_lock)
        {
            _senses.Parameters["$term"].Value = text;
            using var reader = _senses.ExecuteReader();
            var result = new List<Sense>();
            while (reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                result.Add(new Sense(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
            }
            return result;
        }
    }

    private static IEnumerable<string> GlossCandidates(string gloss) =>
        gloss.Split([';', '/'])
            .Select(v => v.Trim())
            .Where(v => v.Length > 0 && !v.StartsWith("CL:", StringComparison.Ordinal))
            .Select(LeadingQuotedHeadword);

    private static string LeadingQuotedHeadword(string value)
    {
        var remaining = value;
        while (remaining.StartsWith('('))
        {
            var closing = remaining.IndexOf(')');
            if (closing < 0) return value;
            remaining = remaining[(closing + 1)..].Trim();
        }
        if (remaining.Length == 0) return value;
        char closingChar;
        switch (remaining[0])
        {
            case '"': closingChar = '"'; break;
            case '“': closingChar = '”'; break;
            default: return value;
        }
        var end = remaining.IndexOf(closingChar, 1);
        if (end <= 1) return value;
        return remaining[1..end].Trim();
    }

    private List<TranslationOption> RankedSenseOptions(string term, List<Sense> senses)
    {
        var rankings = (_ranker?.Rankings(term) ?? [])
            .Where(r => (r.Frequency <= 100_000 || r.ExamTagged) && TranslationResult.TextLength(r.English) > 1)
            .ToList();
        var rankingByEnglish = new Dictionary<string, EnglishRanking>();
        var rankingIndexByEnglish = new Dictionary<string, int>();
        for (var i = 0; i < rankings.Count; i++)
        {
            var key = EnglishWordNormalizer.Normalize(rankings[i].English);
            if (!rankingByEnglish.ContainsKey(key))
            {
                rankingByEnglish[key] = rankings[i];
                rankingIndexByEnglish[key] = i;
            }
        }

        var options = new List<TranslationOption>();
        var sourceSurfaces = new List<string>();
        foreach (var sense in senses)
        {
            var orderPenalty = sense.LineOrder * 0.00000001 + sense.SenseOrder * 0.03;
            var index = 0;
            foreach (var value in GlossCandidates(sense.Gloss))
            {
                var position = index++;
                if (DictionarySurface.Normalize(value) is not { } compact) continue;
                var key = EnglishWordNormalizer.Normalize(compact);
                if (key.Length == 0) continue;
                sourceSurfaces.Add(compact);

                var score = 1.0 - position * 0.06 - orderPenalty;
                if (rankingByEnglish.TryGetValue(key, out var ranking))
                {
                    var frequency = (double)Math.Max(1, ranking.Frequency);
                    score += Math.Max(0, 0.25 - Math.Log10(frequency) * 0.04);
                    score += ranking.Collins * 0.012;
                    score += ranking.Oxford * 0.008;
                    var rankingIndex = rankingIndexByEnglish.GetValueOrDefault(key);
                    if (rankingIndex > 0 && !MatchesRankingSurface(compact, ranking.English))
                    {
                        score -= Math.Min(0.20, rankingIndex * 0.04);
                    }
                }
                if (compact.Contains(' ')) score -= 0.05;
                options.Add(new TranslationOption(compact, score));
            }
        }

        var represented = sourceSurfaces.Select(EnglishWordNormalizer.Normalize).ToHashSet();
        var sourceOptionCount = options.Count;
        if (options.Count == 0)
        {
            return options;
        }
        var floor = options.Min(o => o.Score);
        var supplementCount = 0;
        var rankIndex = 0;
        foreach (var ranking in rankings.Take(6))
        {
            var index = rankIndex++;
            if (DictionarySurface.Normalize(ranking.English) is not { Length: > 0 } compact
                || represented.Contains(EnglishWordNormalizer.Normalize(compact)))
            {
                continue;
            }
            var supportedBySource = ContainsPhrase(compact, sourceSurfaces);
            var supportedByTag = ranking.ExamTagged && sourceOptionCount + supplementCount < 3;
            if (!supportedBySource && !supportedByTag) continue;
            var frequency = (double)Math.Max(1, ranking.Frequency);
            var score = 0.82 - index * 0.035
                + Math.Max(0, 0.25 - Math.Log10(frequency) * 0.04)
                + ranking.Collins * 0.012
                + ranking.Oxford * 0.008;
            score += compact.Contains(' ') ? -0.05 : 0.04;
            if (!supportedBySource)
            {
                score = Math.Min(score, floor - 0.005 - supplementCount * 0.005);
                supplementCount++;
            }
            options.Add(new TranslationOption(compact, score));
        }
        return options;
    }

    private static List<string> PhraseTokens(string value)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var c in value.ToLowerInvariant())
        {
            if (char.IsLetter(c))
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    private static bool ContainsPhrase(string phrase, IEnumerable<string> surfaces)
    {
        var tokens = PhraseTokens(phrase);
        if (tokens.Count == 0) return false;
        var needle = $" {string.Join(' ', tokens)} ";
        return surfaces.Any(s => $" {string.Join(' ', PhraseTokens(s))} ".Contains(needle, StringComparison.Ordinal));
    }

    private static bool MatchesRankingSurface(string surface, string rankingEnglish) =>
        DictionarySurface.Normalize(rankingEnglish) is { } r && string.Equals(surface, r, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _senses.Dispose();
        _connection.Dispose();
    }
}

/// <summary>ECDICT-only fallback. Port of ECDICTDictionary.swift.</summary>
public sealed class EcdictDictionary(EcdictRanker ranker) : IDictionaryEngine
{
    public Task<TranslationResult?> LookupAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var text = request.Candidate.Text.Trim();
        if (text.Length == 0 || DictionaryPolicy.BlockedTerms.Contains(text))
        {
            return Task.FromResult<TranslationResult?>(null);
        }
        var rankings = ranker.FallbackRankings(text);
        if (rankings.Count == 0)
        {
            return Task.FromResult<TranslationResult?>(null);
        }
        var options = rankings.Select((r, i) => new TranslationOption(r.English, 0.70 - i * 0.05));
        return Task.FromResult<TranslationResult?>(new TranslationResult(options));
    }
}
