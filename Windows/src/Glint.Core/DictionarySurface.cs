using System.Globalization;
using System.Text;

namespace Glint.Core;

/// <summary>Normalises dictionary glosses into compact display surfaces. Port of GlintCore.DictionarySurface.</summary>
public static class DictionarySurface
{
    private static readonly string[] LeadingArticles = ["to ", "the ", "a ", "an ", "be ", "of "];

    public static IReadOnlyList<string> Split(string text) =>
        text.Split(';').Select(Normalize).Where(v => v is not null).Select(v => v!).ToList();

    public static string? Normalize(string text)
    {
        var value = text.Trim();
        while (true)
        {
            var opening = value.IndexOf('(');
            if (opening < 0)
            {
                break;
            }
            var closing = value.IndexOf(')', opening);
            if (closing < 0)
            {
                value = value[..opening];
                break;
            }
            value = value.Remove(opening, closing - opening + 1).Trim();
        }
        value = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (var prefix in LeadingArticles)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }
        }
        value = TrimSurfacePunctuation(value);
        if (value.Length == 0 || ContainsHan(value) || IsMetadata(value))
        {
            return null;
        }
        return value;
    }

    private static bool IsTrimmable(char c) =>
        char.IsWhiteSpace(c) || (c != '.' && char.IsPunctuation(c));

    private static string TrimEdges(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && IsTrimmable(value[start])) start++;
        while (end > start && IsTrimmable(value[end - 1])) end--;
        return value[start..end];
    }

    private static string TrimSurfacePunctuation(string value)
    {
        var result = TrimEdges(value);
        if (!result.EndsWith('.') || EndsWithAbbreviation(result))
        {
            return result;
        }
        return TrimEdges(result[..^1]);
    }

    private static bool EndsWithAbbreviation(string value)
    {
        var words = value.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return false;
        }
        var lastWord = words[^1];
        if (AbbreviationSuffixes.Contains(lastWord))
        {
            return true;
        }
        if (lastWord.Length == 2 && char.IsLetter(lastWord[0]))
        {
            return true;
        }
        return lastWord.Length >= 4 && lastWord.Count(c => c == '.') >= 2;
    }

    public static double Penalty(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var penalty = Math.Min(0.20, Math.Max(0, words.Length - 3) * 0.04);
        penalty += Math.Min(0.12, Math.Max(0, TranslationResult.TextLength(text) - 28) * 0.005);
        if (text.ToLowerInvariant().StartsWith("surname ", StringComparison.Ordinal))
        {
            penalty += 0.25;
        }
        return penalty;
    }

    /// <summary>Keep compact surfaces and reject prose that would read as a definition.</summary>
    public static bool IsDisplayable(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var value = text.ToLowerInvariant();
        var padded = $" {value} ";
        return TranslationResult.TextLength(text) <= 48
            && words.Length <= 8
            && !ExplanatoryPrefixes.Any(p => value.StartsWith(p, StringComparison.Ordinal))
            && !ExplanatoryFragments.Any(f => padded.Contains(f, StringComparison.Ordinal))
            && !HasExplanatoryAppositive(value);
    }

    private static List<string> LetterNumberTokens(string value)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        return tokens;
    }

    private static bool HasExplanatoryAppositive(string value)
    {
        var comma = value.IndexOf(',');
        if (comma < 0)
        {
            return false;
        }
        var prefixWordCount = value[..comma].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var tokens = LetterNumberTokens(value[(comma + 1)..].ToLowerInvariant());
        while (tokens.Count > 0 && tokens[0] is "a" or "an" or "the")
        {
            tokens.RemoveAt(0);
        }
        if (tokens.Count == 0)
        {
            return false;
        }
        var first = tokens[0];
        var next = tokens.Count > 1 ? tokens[1] : null;
        if (first is "aka" or "formerly" or "located")
        {
            return true;
        }
        if (first == "one" && next == "of")
        {
            return true;
        }
        if (first == "also" && next is "called" or "known")
        {
            return true;
        }
        if (prefixWordCount > 1 && tokens.Take(4).Any(AppositiveHeadNouns.Contains))
        {
            return true;
        }
        if (AppositiveHeadNouns.Contains(first))
        {
            if (prefixWordCount > 1)
            {
                return true;
            }
            return next is not null && AppositivePrepositions.Contains(next);
        }
        return DescriptorNationalities.Contains(first)
            && tokens.Skip(1).Any(AppositiveHeadNouns.Contains);
    }

    internal static bool ContainsHan(string text) =>
        text.EnumerateRunes().Any(r => r.Value is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF));

    private static bool IsMetadata(string text)
    {
        var value = text.ToLowerInvariant();
        return value.StartsWith("see ", StringComparison.Ordinal)
            || value.StartsWith("variant of ", StringComparison.Ordinal)
            || value.StartsWith("old variant ", StringComparison.Ordinal)
            || value.StartsWith("abbr. for ", StringComparison.Ordinal)
            || value.StartsWith("taiwan pr.", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> AbbreviationSuffixes = ["co.", "corp.", "dr.", "etc.", "inc.", "jr.", "ltd.", "mr.", "mrs.", "ms.", "sr.", "st."];

    private static readonly HashSet<string> AppositivePrepositions = ["at", "from", "in", "of", "on", "with"];

    private static readonly HashSet<string> AppositiveHeadNouns = ["abbreviation", "acronym", "actor", "actress", "agency", "animal", "app", "application", "artist", "author", "band", "bank", "belief", "bird", "businessman", "businesswoman", "capital", "character", "chemical", "city", "club", "code", "committee", "company", "compound", "concept", "condition", "corporation", "country", "county", "currency", "deity", "device", "dialect", "dish", "disease", "district", "doctrine", "drink", "emperor", "festival", "film", "fish", "food", "game", "gang", "general", "god", "goddess", "group", "insect", "institution", "instrument", "island", "islands", "king", "lake", "language", "leader", "machine", "manga", "mark", "mathematician", "missionary", "monk", "movement", "municipality", "musician", "name", "novel", "number", "officer", "organization", "organisation", "painter", "party", "peninsula", "philosopher", "physicist", "plant", "poet", "politician", "president", "prefecture", "priest", "province", "queen", "region", "revolutionary", "river", "ruler", "sauce", "scholar", "scientist", "sea", "series", "singer", "soldier", "species", "state", "strait", "symbol", "syndrome", "system", "team", "term", "territory", "theory", "title", "tool", "town", "tree", "university", "village", "volcano", "website", "writer"];

    private static readonly HashSet<string> DescriptorNationalities = ["american", "asian", "australian", "austrian", "belgian", "british", "byzantine", "canadian", "chinese", "dutch", "english", "european", "french", "german", "greek", "indian", "iranian", "iraqi", "italian", "japanese", "korean", "ottoman", "portuguese", "roman", "russian", "spanish", "swedish", "swiss", "taiwanese", "turkish", "uk", "us", "usa"];

    private static readonly string[] ExplanatoryPrefixes = ["degree of ", "emergency number for ", "fig. ", "lit. ", "name of ", "nickname of ", "one who ", "person who ", "refers to ", "someone who ", "system where ", "used as ", "used for ", "used in "];

    private static readonly string[] ExplanatoryFragments = [" also called ", " also known as ", " established in ", " founded in ", " i.e. ", " located in ", " namely "];
}
