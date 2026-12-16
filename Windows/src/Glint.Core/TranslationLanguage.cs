namespace Glint.Core;

public enum TranslationTarget
{
    English,
    Japanese,
    Spanish,
    French,
    German,
    Russian,
}

public static class TranslationTargetExtensions
{
    private sealed record Profile(
        string Code,
        string ChineseDisplayName,
        string EnglishDisplayName,
        string SpeechLocale,
        bool SupportsDictionaryRouting,
        bool SupportsPartsOfSpeech,
        bool SupportsMultipleMeanings,
        bool AllowsHanOutput);

    private static Profile Get(TranslationTarget target) => target switch
    {
        TranslationTarget.English => new("en", "英语", "English", "en-US", true, true, true, false),
        TranslationTarget.Japanese => new("ja", "日语", "Japanese", "ja-JP", false, false, false, true),
        TranslationTarget.Spanish => new("es", "西班牙语", "Spanish", "es-ES", false, false, false, false),
        TranslationTarget.French => new("fr", "法语", "French", "fr-FR", false, false, false, false),
        TranslationTarget.German => new("de", "德语", "German", "de-DE", false, false, false, false),
        TranslationTarget.Russian => new("ru", "俄语", "Russian", "ru-RU", false, false, false, false),
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    public static string Code(this TranslationTarget t) => Get(t).Code;
    public static string ChineseDisplayName(this TranslationTarget t) => Get(t).ChineseDisplayName;
    public static string EnglishDisplayName(this TranslationTarget t) => Get(t).EnglishDisplayName;
    public static string SpeechLocale(this TranslationTarget t) => Get(t).SpeechLocale;
    public static bool SupportsDictionaryRouting(this TranslationTarget t) => Get(t).SupportsDictionaryRouting;
    public static bool SupportsPartsOfSpeech(this TranslationTarget t) => Get(t).SupportsPartsOfSpeech;
    public static bool SupportsMultipleMeanings(this TranslationTarget t) => Get(t).SupportsMultipleMeanings;
    public static bool AllowsHanOutput(this TranslationTarget t) => Get(t).AllowsHanOutput;

    public static TranslationTarget? FromCode(string code) =>
        Enum.GetValues<TranslationTarget>().Cast<TranslationTarget?>().FirstOrDefault(t => t!.Value.Code() == code);
}

/// <summary>Source language is always Simplified Chinese.</summary>
public readonly record struct TranslationDirection(TranslationTarget Target)
{
    public const string Source = "zh-Hans";
    public static readonly TranslationDirection ChineseToEnglish = new(TranslationTarget.English);
}

public sealed record TranslationRequest(Candidate Candidate, TranslationDirection Direction);
