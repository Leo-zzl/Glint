using System.Text;

namespace Glint.Core;

/// <summary>Declaration order is the display order (matches the macOS CaseIterable order).</summary>
public enum PartOfSpeech
{
    Noun,
    Verb,
    Adjective,
    Adverb,
    Preposition,
    Pronoun,
    Conjunction,
    Determiner,
    Numeral,
    Interjection,
}

public static class PartOfSpeechExtensions
{
    public static string Abbreviation(this PartOfSpeech value) => value switch
    {
        PartOfSpeech.Noun => "n.",
        PartOfSpeech.Verb => "v.",
        PartOfSpeech.Adjective => "adj.",
        PartOfSpeech.Adverb => "adv.",
        PartOfSpeech.Preposition => "prep.",
        PartOfSpeech.Pronoun => "pron.",
        PartOfSpeech.Conjunction => "conj.",
        PartOfSpeech.Determiner => "det.",
        PartOfSpeech.Numeral => "num.",
        PartOfSpeech.Interjection => "interj.",
        _ => "",
    };

    public static string RawValue(this PartOfSpeech value) => value.ToString().ToLowerInvariant();

    public static PartOfSpeech? Parse(string token)
    {
        return token.Trim().ToLowerInvariant() switch
        {
            "n" or "n." or "noun" => PartOfSpeech.Noun,
            "v" or "v." or "verb" => PartOfSpeech.Verb,
            "adj" or "adj." or "adjective" => PartOfSpeech.Adjective,
            "adv" or "adv." or "adverb" => PartOfSpeech.Adverb,
            "prep" or "prep." or "preposition" => PartOfSpeech.Preposition,
            "pron" or "pron." or "pronoun" => PartOfSpeech.Pronoun,
            "conj" or "conj." or "conjunction" => PartOfSpeech.Conjunction,
            "det" or "det." or "determiner" => PartOfSpeech.Determiner,
            "num" or "num." or "numeral" => PartOfSpeech.Numeral,
            "interj" or "interj." or "interjection" => PartOfSpeech.Interjection,
            _ => null,
        };
    }

    public static IReadOnlyList<PartOfSpeech> Normalized(IEnumerable<PartOfSpeech> values, int limit = 2)
    {
        var set = values.ToHashSet();
        return Enum.GetValues<PartOfSpeech>()
            .Where(set.Contains)
            .Take(Math.Max(0, limit))
            .ToList();
    }

    /// <summary>Returns a lookup key when the text is a single Latin word without Han characters.</summary>
    public static string? SingleEnglishWordKey(string text)
    {
        var value = text.Trim();
        if (value.Length == 0 || value.Any(char.IsWhiteSpace))
        {
            return null;
        }
        var hasLatinLetter = value.Any(c => c < 128 && char.IsLetter(c));
        var hasHan = value.EnumerateRunes().Any(r => r.Value is >= 0x4E00 and <= 0x9FFF);
        if (!hasLatinLetter || hasHan)
        {
            return null;
        }
        return value.Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
