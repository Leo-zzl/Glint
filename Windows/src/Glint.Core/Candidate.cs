using System.Globalization;
using System.Text;

namespace Glint.Core;

public enum CandidateKind
{
    Word,
    Phrase,
    Sentence,
    Unknown,
}

public sealed record Candidate(string Text, CandidateKind Kind = CandidateKind.Unknown);

public sealed record TranslationOption
{
    public TranslationOption(string text, double score, IEnumerable<PartOfSpeech>? partsOfSpeech = null)
    {
        Text = text;
        Score = double.IsFinite(score) ? score : 0;
        PartsOfSpeech = PartOfSpeechExtensions.Normalized(partsOfSpeech ?? []);
    }

    public string Text { get; }
    public double Score { get; }
    public IReadOnlyList<PartOfSpeech> PartsOfSpeech { get; }
}

/// <summary>
/// Ranked, de-duplicated translation options. Mirrors GlintCore.TranslationResult.
/// </summary>
public sealed class TranslationResult
{
    public TranslationResult(string text)
    {
        Options = [new TranslationOption(text, 1)];
    }

    public TranslationResult(IEnumerable<TranslationOption> options)
    {
        var sorted = options
            .Where(o => o.Text.Length > 0)
            .OrderByDescending(o => o.Score)
            .ThenBy(o => o.Text, StringComparer.Ordinal)
            .ToList();
        var indexes = new Dictionary<string, int>();
        var merged = new List<TranslationOption>();
        foreach (var option in sorted)
        {
            var key = DedupeKey(option.Text);
            if (indexes.TryGetValue(key, out var index))
            {
                var existing = merged[index];
                merged[index] = new TranslationOption(
                    existing.Text,
                    existing.Score,
                    existing.PartsOfSpeech.Concat(option.PartsOfSpeech));
            }
            else
            {
                indexes[key] = merged.Count;
                merged.Add(option);
            }
        }
        Options = merged;
    }

    public IReadOnlyList<TranslationOption> Options { get; }

    public string Text => Options.Count > 0 ? Options[0].Text : "";

    public string DisplayText
    {
        get
        {
            var selected = new List<string>();
            var length = 0;
            foreach (var option in Options.Take(3))
            {
                var separatorLength = selected.Count == 0 ? 0 : 3;
                var proposed = length + separatorLength + TextLength(option.Text);
                if (selected.Count > 0 && proposed > 48)
                {
                    break;
                }
                selected.Add(option.Text);
                length = proposed;
            }
            return string.Join(" · ", selected);
        }
    }

    public TranslationResult PrimaryOnly =>
        Options.Count > 1 ? new TranslationResult(Options.Take(1)) : this;

    /// <summary>Number of user-perceived characters (grapheme clusters).</summary>
    public static int TextLength(string text) => new StringInfo(text).LengthInTextElements;

    private static string DedupeKey(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.ToLowerInvariant().EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                builder.Append(rune.ToString());
            }
        }
        return builder.ToString();
    }
}

public enum TranslationMode
{
    SmartFusion,
    DictionaryFirst,
    ModelFirst,
}

public enum CandidateTranslationScope
{
    Selected,
    Row,
}
