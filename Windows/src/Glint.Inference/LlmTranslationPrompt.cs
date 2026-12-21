using System.Text;
using Glint.Core;

namespace Glint.Inference;

/// <summary>
/// Prompt and output cleanup for chat models. Ports MLXTranslationEngine.qwenSystemPrompt
/// and MLXTranslationEngine.clean from the macOS app so every model sees the same contract.
/// </summary>
public enum PromptStyle
{
    /// <summary>System instruction plus the candidate as the user message (general chat models).</summary>
    Instruction,
    /// <summary>Google TranslateGemma: one user message in its own translator template, no system message.</summary>
    TranslateGemma,
}

public static class LlmTranslationPrompt
{
    public static PromptStyle StyleFor(string model) =>
        model.Contains("translategemma", StringComparison.OrdinalIgnoreCase)
        || model.Contains("translate-gemma", StringComparison.OrdinalIgnoreCase)
            ? PromptStyle.TranslateGemma
            : PromptStyle.Instruction;

    /// <summary>
    /// TranslateGemma's own prompt format: source and target named with their language codes,
    /// an instruction to output only the translation, then two blank lines and the text.
    /// </summary>
    public static string TranslateGemma(string input, TranslationTarget target)
    {
        var language = target.EnglishDisplayName();
        var code = target.Code();
        return $"You are a professional Chinese (zh-Hans) to {language} ({code}) translator. "
            + $"Your goal is to accurately convey the meaning and nuances of the original Chinese text "
            + $"while adhering to {language} grammar, vocabulary, and cultural sensitivities.\n"
            + $"Produce only the {language} translation, without any additional explanations or commentary. "
            + $"Please translate the following Chinese text into {language}:\n\n\n{input}";
    }

    public static string System(TranslationTarget target) =>
        $"""
        You translate Chinese into natural {target.EnglishDisplayName()} for a typing companion.
        Output only one line in {target.EnglishDisplayName()}. Never explain, quote, label, or repeat the input.
        For a word or short term, output its most common {target.EnglishDisplayName()} equivalent.
        For a sentence, produce a concise, natural translation.
        """;

    private static readonly string[] Markers = ["<|im_end|>", "<|endoftext|>", "</s>", "<|im_start|>"];

    public static string? Clean(string? raw, TranslationTarget target)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var value = raw;
        foreach (var marker in Markers)
        {
            value = value.Replace(marker, "", StringComparison.Ordinal);
        }
        var closing = value.LastIndexOf("</think>", StringComparison.Ordinal);
        if (closing >= 0)
        {
            value = value[(closing + "</think>".Length)..];
        }
        if (value.Contains("<think>", StringComparison.Ordinal))
        {
            return null;
        }
        var firstLine = value
            .Split('\n', '\r')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0);
        if (firstLine is null)
        {
            return null;
        }

        var output = firstLine;
        var prefixes = new List<string>
        {
            "Translation:",
            $"{target.EnglishDisplayName()}:",
            "翻译：",
            $"{target.ChineseDisplayName()}：",
        };
        if (target == TranslationTarget.English)
        {
            prefixes.Add("英文：");
        }
        if (target == TranslationTarget.Japanese)
        {
            prefixes.AddRange(["翻訳：", "日文：", "日语："]);
        }
        foreach (var prefix in prefixes)
        {
            if (output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                output = output[prefix.Length..].Trim();
            }
        }
        output = output.Trim('"', '\'', '“', '”', '‘', '’').Replace("**", "", StringComparison.Ordinal).Trim();
        return TranslationTextPolicy.IsDisplayable(output, target) ? output : null;
    }

    /// <summary>Small models sometimes answer a very short input by echoing the instructions.</summary>
    public static bool IsInstructionEcho(string output, string input)
    {
        if (input.Trim().Length > 8)
        {
            return false;
        }
        var builder = new StringBuilder();
        foreach (var ch in output.ToLowerInvariant())
        {
            builder.Append(char.IsLetter(ch) ? ch : ' ');
        }
        var words = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var value = string.Join(' ', words);
        string[] markers =
        [
            "translate the following",
            "translated result",
            "additional explanation",
            "directly output the translation",
            "word or short word",
            "most common concise english equivalent",
            "just output one answer",
            "list of synonyms",
        ];
        var markerCount = markers.Count(value.Contains);
        if (markerCount >= 2 && words.Length >= 8)
        {
            return true;
        }
        return words.Length >= 12
            && (value.Contains("translation") || value.Contains("translate"))
            && (value.Contains("explanation") || value.Contains("synonym"));
    }
}
