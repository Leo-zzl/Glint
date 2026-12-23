using System.Text.Json.Nodes;

namespace Glint.Inference;

public enum TranslationProvider
{
    /// <summary>Dictionary only.</summary>
    None,
    /// <summary>llama.cpp llama-server on this computer (started by Glint or already running).</summary>
    LocalLlama,
    /// <summary>Ollama on this computer (OpenAI-compatible endpoint on port 11434).</summary>
    Ollama,
    DeepSeek,
    /// <summary>Kimi Code membership endpoint (OpenAI-compatible).</summary>
    Kimi,
    /// <summary>Any other OpenAI-compatible chat-completions service.</summary>
    Custom,
}

/// <summary>Defaults and request shaping for each provider.</summary>
public static class TranslationProviders
{
    public const int DefaultLlamaPort = 8089;
    public const string DefaultOllamaModel = "translategemma:4b";

    public static string DisplayName(this TranslationProvider provider) => provider switch
    {
        TranslationProvider.None => "不使用（仅内置词典）",
        TranslationProvider.LocalLlama => "本地 llama 模型（llama.cpp）",
        TranslationProvider.Ollama => "本地 Ollama 模型（推荐 TranslateGemma）",
        TranslationProvider.DeepSeek => "DeepSeek API",
        TranslationProvider.Kimi => "Kimi Code API",
        TranslationProvider.Custom => "其他 OpenAI 兼容服务",
        _ => provider.ToString(),
    };

    /// <summary>True when candidate text leaves this computer.</summary>
    public static bool IsRemote(this TranslationProvider provider) =>
        provider is TranslationProvider.DeepSeek or TranslationProvider.Kimi or TranslationProvider.Custom;

    /// <summary>Providers configured with an address and model name in settings.</summary>
    public static bool UsesEndpointFields(this TranslationProvider provider) =>
        provider.IsRemote() || provider == TranslationProvider.Ollama;

    public static bool NeedsApiKey(this TranslationProvider provider) =>
        provider is TranslationProvider.DeepSeek or TranslationProvider.Kimi;

    public static string DefaultBaseUrl(this TranslationProvider provider) => provider switch
    {
        TranslationProvider.DeepSeek => "https://api.deepseek.com",
        TranslationProvider.Kimi => "https://api.kimi.com/coding/v1",
        TranslationProvider.LocalLlama => LocalUrl(DefaultLlamaPort),
        TranslationProvider.Ollama => "http://127.0.0.1:11434/v1",
        _ => "",
    };

    public static string DefaultModel(this TranslationProvider provider) => provider switch
    {
        TranslationProvider.DeepSeek => "deepseek-flash",
        TranslationProvider.Kimi => "kimi-for-coding",
        // llama-server serves whichever model it loaded and ignores the name.
        TranslationProvider.LocalLlama => "local",
        TranslationProvider.Ollama => DefaultOllamaModel,
        _ => "",
    };

    public static string LocalUrl(int port) => $"http://127.0.0.1:{port}/v1";

    public static ChatTranslationOptions Options(TranslationProvider provider, Uri baseUrl, string model, string? apiKey)
    {
        var options = new ChatTranslationOptions
        {
            BaseUrl = baseUrl,
            Model = string.IsNullOrWhiteSpace(model) ? provider.DefaultModel() : model.Trim(),
            ApiKey = apiKey,
        };
        options = options with { Style = LlmTranslationPrompt.StyleFor(options.Model) };
        return provider switch
        {
            TranslationProvider.LocalLlama => options with
            {
                // Qwen3-style hybrid models: answer directly instead of thinking first.
                ExtraBody = new Dictionary<string, JsonNode?>
                {
                    ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
                },
                Timeout = TimeSpan.FromSeconds(30),
            },
            TranslationProvider.Ollama => options with
            {
                // The first request after Ollama unloads the model has to load it again.
                Timeout = TimeSpan.FromSeconds(60),
            },
            TranslationProvider.DeepSeek => options with
            {
                // Thinking is on by default and would add seconds to every candidate.
                ExtraBody = new Dictionary<string, JsonNode?>
                {
                    ["thinking"] = new JsonObject { ["type"] = "disabled" },
                },
                Debounce = TimeSpan.FromMilliseconds(250),
                Timeout = TimeSpan.FromSeconds(15),
            },
            TranslationProvider.Kimi => options with
            {
                // Reasoning models reject or ignore temperature; leave room for thinking tokens.
                Temperature = null,
                MaxTokens = 4096,
                ExtraBody = new Dictionary<string, JsonNode?>
                {
                    ["thinking"] = new JsonObject { ["type"] = "disabled" },
                },
                Debounce = TimeSpan.FromMilliseconds(250),
                Timeout = TimeSpan.FromSeconds(30),
            },
            _ => options with
            {
                MaxTokens = 512,
                Debounce = options.IsLoopback ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250),
            },
        };
    }
}
