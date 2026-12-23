using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Glint.Core;
using Glint.Inference;
using Xunit;

namespace Glint.Tests;

public class InferenceTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Reply(string content, HttpStatusCode status = HttpStatusCode.OK)
    {
        var json = new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } } },
        };
        return new HttpResponseMessage(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private static TranslationRequest Sentence(string text, TranslationTarget target = TranslationTarget.English) =>
        new(new Candidate(text, CandidateKind.Sentence), new TranslationDirection(target));

    [Fact]
    public async Task DeepSeekRequestDisablesThinkingAndSendsKey()
    {
        var handler = new FakeHandler((_, _) => Reply("It's a nice day today."));
        var options = TranslationProviders.Options(TranslationProvider.DeepSeek, new Uri("https://api.deepseek.com"), "", "sk-test") with { Debounce = TimeSpan.Zero };
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        var result = await engine.TranslateAsync(Sentence("今天天气不错"));

        Assert.Equal("It's a nice day today.", result?.Text);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer sk-test", request.Headers.Authorization!.ToString());
        var json = JsonNode.Parse(body)!;
        Assert.Equal("deepseek-flash", json["model"]!.GetValue<string>());
        Assert.Equal("disabled", json["thinking"]!["type"]!.GetValue<string>());
        Assert.Equal("今天天气不错", json["messages"]![1]!["content"]!.GetValue<string>());
        Assert.Contains("English", json["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task KimiRequestOmitsTemperature()
    {
        var handler = new FakeHandler((_, _) => Reply("Let's go for a walk."));
        var options = TranslationProviders.Options(TranslationProvider.Kimi, new Uri(TranslationProvider.Kimi.DefaultBaseUrl()), "", "key") with { Debounce = TimeSpan.Zero };
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        await engine.TranslateAsync(Sentence("我们去散步吧"));

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.kimi.com/coding/v1/chat/completions", request.RequestUri!.ToString());
        var json = JsonNode.Parse(body)!.AsObject();
        Assert.False(json.ContainsKey("temperature"));
        Assert.Equal("kimi-for-coding", json["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task LocalLlamaTurnsOffQwenThinkingAndHasNoKey()
    {
        var handler = new FakeHandler((_, _) => Reply("<think>\n\n</think>\n\nThe meeting is moved to tomorrow."));
        var options = TranslationProviders.Options(TranslationProvider.LocalLlama, new Uri(TranslationProviders.LocalUrl(8089)), "", null);
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        var result = await engine.TranslateAsync(Sentence("会议改到明天了"));

        Assert.Equal("The meeting is moved to tomorrow.", result?.Text);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("http://127.0.0.1:8089/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.False(JsonNode.Parse(body)!["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.True(options.IsLoopback);
    }

    [Fact]
    public async Task ServerErrorBecomesReadableException()
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("{\"error\":{\"message\":\"Authentication Fails\"}}"),
        });
        var options = TranslationProviders.Options(TranslationProvider.DeepSeek, new Uri("https://api.deepseek.com"), "", "bad") with { Debounce = TimeSpan.Zero };
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        var error = await Assert.ThrowsAsync<TranslationEngineException>(() => engine.TranslateAsync(Sentence("你好世界")));
        Assert.Contains("401", error.Message);
        Assert.Contains("Authentication Fails", error.Message);
    }

    [Fact]
    public async Task DebounceIsCancelledBeforeAnyRequest()
    {
        var handler = new FakeHandler((_, _) => Reply("unused"));
        var options = TranslationProviders.Options(TranslationProvider.DeepSeek, new Uri("https://api.deepseek.com"), "", "k");
        using var engine = new ChatCompletionTranslationEngine(options, handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.TranslateAsync(Sentence("这是一个很长的句子"), cts.Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ChineseEchoIsNotDisplayedForEnglish()
    {
        var handler = new FakeHandler((_, _) => Reply("今天天气不错"));
        var options = TranslationProviders.Options(TranslationProvider.Custom, new Uri("http://127.0.0.1:1234/v1"), "m", null);
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        Assert.Null(await engine.TranslateAsync(Sentence("今天天气不错")));
    }

    [Theory]
    [InlineData("Translation: Hello there", "Hello there")]
    [InlineData("\"Good morning\"\nExplanation: greeting", "Good morning")]
    [InlineData("**See you tomorrow**", "See you tomorrow")]
    [InlineData("<think>still thinking", null)]
    [InlineData("   ", null)]
    public void CleanMatchesMacBehaviour(string raw, string? expected)
    {
        Assert.Equal(expected, LlmTranslationPrompt.Clean(raw, TranslationTarget.English));
    }

    [Fact]
    public void JapaneseKeepsHanCharacters()
    {
        Assert.Equal("今日はいい天気です", LlmTranslationPrompt.Clean("日语：今日はいい天気です", TranslationTarget.Japanese));
    }

    [Fact]
    public void InstructionEchoIsDetectedForShortInput()
    {
        Assert.True(LlmTranslationPrompt.IsInstructionEcho(
            "Translate the following text, just output one answer without additional explanation", "苹果"));
        Assert.False(LlmTranslationPrompt.IsInstructionEcho("apple", "苹果"));
    }

    [Fact]
    public async Task MemoDoesNotCacheMissesAndRetriesAfterForeignCancellation()
    {
        var memo = new TranslationMemo();
        var calls = 0;
        Assert.Null(await memo.GetOrAddAsync("k", () => { calls++; return Task.FromResult<TranslationResult?>(null); }));
        Assert.Null(await memo.GetOrAddAsync("k", () => { calls++; return Task.FromResult<TranslationResult?>(null); }));
        Assert.Equal(2, calls);

        using var first = new CancellationTokenSource();
        var gate = new TaskCompletionSource();
        var firstTask = memo.GetOrAddAsync("s", async token =>
        {
            await gate.Task.WaitAsync(token);
            return new TranslationResult("first");
        }, first.Token);
        var secondTask = memo.GetOrAddAsync("s", _ => Task.FromResult<TranslationResult?>(new TranslationResult("second")), CancellationToken.None);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstTask);
        Assert.Equal("second", (await secondTask)?.Text);
    }

    [Fact]
    public async Task TruncatedReplyIsRejected()
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"The meeting was moved to\"}}]}"),
        });
        var options = TranslationProviders.Options(TranslationProvider.Custom, new Uri("http://127.0.0.1:1234/v1"), "m", null);
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        await Assert.ThrowsAsync<TranslationEngineException>(() => engine.TranslateAsync(Sentence("会议改到明天下午三点了")));
    }

    [Fact]
    public async Task MemoDropsResultsStartedBeforeClear()
    {
        var memo = new TranslationMemo();
        var gate = new TaskCompletionSource<TranslationResult?>();
        var pending = memo.GetOrAddAsync("k", () => gate.Task);
        memo.Clear();
        gate.SetResult(new TranslationResult("old model"));
        Assert.Equal("old model", (await pending)?.Text);

        var fresh = await memo.GetOrAddAsync("k", () => Task.FromResult<TranslationResult?>(new TranslationResult("new model")));
        Assert.Equal("new model", fresh?.Text);
    }

    [Theory]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":{}}")]
    [InlineData("[1,2]")]
    [InlineData("{\"choices\":[\"x\"]}")]
    public async Task UnexpectedShapeIsAReadableError(string body)
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        var options = TranslationProviders.Options(TranslationProvider.Custom, new Uri("http://127.0.0.1:1234/v1"), "m", null);
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        await Assert.ThrowsAsync<TranslationEngineException>(() => engine.TranslateAsync(Sentence("今天天气不错")));
    }

    [Fact]
    public async Task OllamaTranslateGemmaUsesSingleUserMessageTemplate()
    {
        var handler = new FakeHandler((_, _) => Reply("The weather is nice today, let's go for a walk in the park."));
        var options = TranslationProviders.Options(TranslationProvider.Ollama, new Uri(TranslationProvider.Ollama.DefaultBaseUrl()), "", null);
        using var engine = new ChatCompletionTranslationEngine(options, handler);

        var result = await engine.TranslateAsync(Sentence("今天天气不错，我们去公园散步吧。"));

        Assert.Equal("The weather is nice today, let's go for a walk in the park.", result?.Text);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
        var json = JsonNode.Parse(body)!;
        Assert.Equal("translategemma:4b", json["model"]!.GetValue<string>());
        var message = Assert.Single(json["messages"]!.AsArray())!;
        Assert.Equal("user", message["role"]!.GetValue<string>());
        var content = message["content"]!.GetValue<string>();
        Assert.StartsWith("You are a professional Chinese (zh-Hans) to English (en) translator.", content);
        Assert.EndsWith("into English:\n\n\n今天天气不错，我们去公园散步吧。", content);
        Assert.False(json.AsObject().ContainsKey("chat_template_kwargs"));
        Assert.True(options.IsLoopback);
    }

    [Theory]
    [InlineData("translategemma:4b", PromptStyle.TranslateGemma)]
    [InlineData("TranslateGemma:12b-it-q4_K_M", PromptStyle.TranslateGemma)]
    [InlineData("qwen3:4b", PromptStyle.Instruction)]
    [InlineData("deepseek-flash", PromptStyle.Instruction)]
    public void PromptStyleFollowsModelName(string model, PromptStyle expected)
    {
        Assert.Equal(expected, LlmTranslationPrompt.StyleFor(model));
    }

    [Fact]
    public void TranslateGemmaTemplateNamesTargetLanguage()
    {
        var prompt = LlmTranslationPrompt.TranslateGemma("你好", TranslationTarget.Japanese);
        Assert.Contains("to Japanese (ja) translator", prompt);
        Assert.Contains("Produce only the Japanese translation", prompt);
    }
}
