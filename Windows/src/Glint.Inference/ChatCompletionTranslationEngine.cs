using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glint.Core;

namespace Glint.Inference;

/// <summary>Connection settings for one OpenAI-compatible chat-completions endpoint.</summary>
public sealed record ChatTranslationOptions
{
    /// <summary>Base URL such as https://api.deepseek.com or http://127.0.0.1:8089/v1.</summary>
    public required Uri BaseUrl { get; init; }

    public required string Model { get; init; }

    public string? ApiKey { get; init; }

    /// <summary>Null leaves the provider default (some reasoning models reject a temperature).</summary>
    public double? Temperature { get; init; } = 0;

    public int MaxTokens { get; init; } = 512;

    public PromptStyle Style { get; init; } = PromptStyle.Instruction;

    /// <summary>Provider-specific fields merged into the request body.</summary>
    public IReadOnlyDictionary<string, JsonNode?> ExtraBody { get; init; } = new Dictionary<string, JsonNode?>();

    /// <summary>Waits this long before sending so fast candidate changes never reach the server.</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.Zero;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    public Uri Endpoint => new(BaseUrl.ToString().TrimEnd('/') + "/chat/completions");

    public bool IsLoopback => BaseUrl.IsLoopback;
}

/// <summary>A request that reached the server but produced no usable translation.</summary>
public sealed class TranslationEngineException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Translates candidates with any OpenAI-compatible chat-completions server: a local
/// llama.cpp llama-server, DeepSeek, Kimi Code, or another compatible service.
/// Only the current candidate text is sent; nothing is stored.
/// </summary>
public sealed class ChatCompletionTranslationEngine : ITranslationEngine, IDisposable
{
    public const int MaxInputLength = 500;

    private readonly ChatTranslationOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public ChatCompletionTranslationEngine(ChatTranslationOptions options, HttpMessageHandler? handler = null)
    {
        _options = options;
        if (handler is null)
        {
            // A local server must never go through the corporate proxy.
            handler = new SocketsHttpHandler
            {
                // Remote services go through the Windows system proxy (Settings > Network >
                // Proxy, including PAC/auto-detect); a local server never does.
                UseProxy = !options.IsLoopback,
                // Never follow redirects: a local server must not bounce candidates off this
                // computer, and chat APIs have no reason to redirect a POST.
                AllowAutoRedirect = false,
                Proxy = options.IsLoopback ? null : SystemProxy.Create(),
                // Corporate proxies usually want the signed-in Windows account.
                DefaultProxyCredentials = CredentialCache.DefaultCredentials,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            };
            _ownsClient = true;
        }
        _http = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    public ChatTranslationOptions Options => _options;

    public bool Supports(TranslationDirection direction) => true;

    public async Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var input = request.Candidate.Text.Trim();
        if (input.Length == 0 || input.Length > MaxInputLength)
        {
            return null;
        }
        if (_options.Debounce > TimeSpan.Zero)
        {
            await Task.Delay(_options.Debounce, cancellationToken);
        }
        var raw = await CompleteAsync(input, request.Direction.Target, cancellationToken);
        var cleaned = LlmTranslationPrompt.Clean(raw, request.Direction.Target);
        if (cleaned is null || LlmTranslationPrompt.IsInstructionEcho(cleaned, input))
        {
            return null;
        }
        return new TranslationResult(cleaned);
    }

    /// <summary>Sends one translation and returns the raw reply text; throws with a readable message.</summary>
    public async Task<string?> CompleteAsync(string input, TranslationTarget target, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
        {
            Content = new StringContent(BuildBody(input, target).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey.Trim());
        }
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TranslationEngineException($"请求超时（{_options.Timeout.TotalSeconds:0} 秒）");
        }
        catch (HttpRequestException error)
        {
            throw new TranslationEngineException($"无法连接 {_options.BaseUrl.Host}：{error.Message}", error);
        }
        using (response)
        {
            string text;
            try
            {
                text = await response.Content.ReadAsStringAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TranslationEngineException($"请求超时（{_options.Timeout.TotalSeconds:0} 秒）");
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new TranslationEngineException($"服务返回 {(int)response.StatusCode}：{ErrorMessage(text)}");
            }
            return ParseContent(text);
        }
    }

    internal JsonObject BuildBody(string input, TranslationTarget target)
    {
        var body = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = _options.Style == PromptStyle.TranslateGemma
                ? new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = LlmTranslationPrompt.TranslateGemma(input, target) },
                }
                : new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = LlmTranslationPrompt.System(target) },
                    new JsonObject { ["role"] = "user", ["content"] = input },
                },
            ["max_tokens"] = _options.MaxTokens,
            ["stream"] = false,
        };
        if (_options.Temperature is { } temperature)
        {
            body["temperature"] = temperature;
        }
        foreach (var (key, value) in _options.ExtraBody)
        {
            body[key] = value?.DeepClone();
        }
        return body;
    }

    internal static string? ParseContent(string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            if (root is not JsonObject obj
                || !obj.TryGetPropertyValue("choices", out var choices)
                || choices is not JsonArray { Count: > 0 } list
                || list[0] is not JsonObject choice)
            {
                throw new TranslationEngineException("服务返回的内容不是 chat/completions 格式");
            }
            var finish = choice["finish_reason"];
            if (finish?.GetValueKind() == JsonValueKind.String && finish.GetValue<string>() == "length")
            {
                // A cut-off sentence must never be shown or cached as a translation.
                throw new TranslationEngineException("译文超出长度上限被截断");
            }
            var content = choice["message"] is JsonObject message ? message["content"] : null;
            return content?.GetValueKind() == JsonValueKind.String ? content.GetValue<string>() : null;
        }
        catch (JsonException error)
        {
            throw new TranslationEngineException("服务返回的内容不是有效的 JSON", error);
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            var root = JsonNode.Parse(body);
            var error = root?["error"];
            var message = error?.GetValueKind() == JsonValueKind.Object ? error["message"] : error;
            if (message?.GetValueKind() == JsonValueKind.String)
            {
                return Truncate(message.GetValue<string>());
            }
        }
        catch (JsonException)
        {
        }
        return Truncate(body);
    }

    private static string Truncate(string value)
    {
        value = value.Trim();
        return value.Length <= 160 ? value : value[..160] + "…";
    }

    public void Dispose() => _http.Dispose();
}
