namespace Glint.Core;

public static class CandidateClassifier
{
    private const string SentenceMarks = "。！？!?；;…\n";

    private static readonly string[] SentenceCues =
    [
        "吗", "呢", "吧", "呀", "嘛",
        "什么", "怎么", "为什么", "如何", "哪", "谁",
        "是否", "多少", "几时", "多久",
        "这个", "那个", "这些", "那些",
        "可以", "需要", "应该", "已经", "正在", "还是",
        "因为", "所以", "如果", "但是", "而且", "然后",
        "请", "帮我", "一下",
    ];

    public static CandidateKind Classify(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return CandidateKind.Unknown;
        }
        if (text.IndexOfAny(SentenceMarks.ToCharArray()) >= 0)
        {
            return CandidateKind.Sentence;
        }
        if (SentenceCues.Any(cue => text.Contains(cue, StringComparison.Ordinal)))
        {
            return CandidateKind.Sentence;
        }
        if (text.Any(char.IsWhiteSpace))
        {
            return CandidateKind.Sentence;
        }
        var count = TranslationResult.TextLength(text);
        if (count >= 5)
        {
            return CandidateKind.Sentence;
        }
        return count >= 2 ? CandidateKind.Phrase : CandidateKind.Word;
    }
}

public static class TranslationTextPolicy
{
    public static bool IsDisplayable(string text, TranslationTarget target)
    {
        var value = text.Trim();
        if (value.Length == 0 || value.Contains('\n') || value.Contains('\r'))
        {
            return false;
        }
        if (target.AllowsHanOutput())
        {
            return true;
        }
        var hanCount = value.EnumerateRunes().Count(r => r.Value is >= 0x4E00 and <= 0x9FFF);
        return hanCount <= Math.Max(1, TranslationResult.TextLength(value) / 5);
    }
}
