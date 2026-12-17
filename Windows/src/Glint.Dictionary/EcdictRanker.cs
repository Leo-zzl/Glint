using Glint.Core;
using Microsoft.Data.Sqlite;

namespace Glint.Dictionary;

public sealed record EnglishRanking(string English, int Frequency, int Collins, int Oxford, bool ExamTagged);

/// <summary>Read-only access to ecdict_rank.sqlite3 (ranks + english_parts_of_speech). Port of ECDICTRanker.</summary>
public sealed class EcdictRanker : IPartOfSpeechProvider, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteCommand _ranks;
    private readonly SqliteCommand? _pos;
    private readonly object _lock = new();

    public EcdictRanker(string databasePath)
    {
        _connection = SqliteHelpers.OpenReadOnly(databasePath);
        _ranks = _connection.CreateCommand();
        _ranks.CommandText = """
            SELECT english, frequency, collins, oxford, exam_tag
            FROM ranks
            WHERE term = $term
            ORDER BY frequency ASC, collins DESC, oxford DESC
            LIMIT 12
            """;
        _ranks.Parameters.Add("$term", SqliteType.Text);
        _ranks.Prepare();
        try
        {
            _pos = _connection.CreateCommand();
            _pos.CommandText = "SELECT parts_of_speech FROM english_parts_of_speech WHERE english_key = $key";
            _pos.Parameters.Add("$key", SqliteType.Text);
            _pos.Prepare();
        }
        catch (SqliteException)
        {
            _pos = null;
        }
    }

    public IReadOnlyList<EnglishRanking> Rankings(string term)
    {
        lock (_lock)
        {
            _ranks.Parameters["$term"].Value = term;
            using var reader = _ranks.ExecuteReader();
            var result = new List<EnglishRanking>();
            while (reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                result.Add(new EnglishRanking(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4) != 0));
            }
            return result;
        }
    }

    public IReadOnlyList<EnglishRanking> FallbackRankings(string term, int maxFrequency = 100_000, int limit = 3) =>
        Rankings(term)
            .Where(r => r.Frequency <= maxFrequency && TranslationResult.TextLength(r.English) > 1)
            .Take(Math.Max(0, limit))
            .ToList();

    public IReadOnlyList<PartOfSpeech> PartsOfSpeech(string englishWord)
    {
        if (_pos is null || PartOfSpeechExtensions.SingleEnglishWordKey(englishWord) is not { } key)
        {
            return [];
        }
        lock (_lock)
        {
            _pos.Parameters["$key"].Value = key;
            var value = _pos.ExecuteScalar() as string;
            return value is null ? [] : EcdictPartOfSpeech.Decode(value);
        }
    }

    public void Dispose()
    {
        _ranks.Dispose();
        _pos?.Dispose();
        _connection.Dispose();
    }
}

internal static class EcdictPartOfSpeech
{
    public static IReadOnlyList<PartOfSpeech> Select(IEnumerable<PartOfSpeech> values) =>
        PartOfSpeechExtensions.Normalized(values.Distinct().Take(2));

    public static IReadOnlyList<PartOfSpeech> Decode(string value) =>
        Select(value.Split('/').Select(PartOfSpeechExtensions.Parse).Where(p => p.HasValue).Select(p => p!.Value));
}

internal static class SqliteHelpers
{
    public static SqliteConnection OpenReadOnly(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Dictionary database not found", path);
        }
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }
}

internal static class EnglishWordNormalizer
{
    private static readonly string[] Prefixes = ["to ", "the ", "a ", "an ", "be ", "of "];

    public static string Normalize(string text)
    {
        var value = text.ToLowerInvariant().Trim();
        foreach (var prefix in Prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                value = value[prefix.Length..];
                break;
            }
        }
        value = new string(value.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '\t').ToArray());
        if (value.Length > 3 && value.EndsWith('s'))
        {
            value = value[..^1];
        }
        return value.Trim();
    }
}
