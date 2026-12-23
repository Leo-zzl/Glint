using Glint.Core;
using Glint.Inference;
using Glint.Platform;

namespace Glint.App;

/// <summary>
/// Owns the sentence-translation engine chosen in settings and forwards to it, so the
/// router never has to be rebuilt. Also starts and stops the local llama-server.
/// </summary>
public sealed class ModelTranslationService : ITranslationEngine, IDisposable
{
    public const string SampleSentence = "今天天气不错，我们去公园散步吧。";

    private readonly Action _statusChanged;
    private readonly Action<TranslationProvider, AppSettings>? _providerWorked;
    /// <summary>The settings the current engine was built from, and the provider it represents.</summary>
    private sealed record Applied(TranslationProvider Primary, AppSettings Settings);

    private Applied? _applied;
    private int _reportedWorking;
    private readonly LlamaServerHost _llama = new();
    private readonly object _lock = new();
    private ITranslationEngine _engine = UnavailableTranslationEngine.Instance;
    // Completed with true once the engine can take requests, false if it never will.
    private Task<bool> _ready = Task.FromResult(true);
    private string? _configKey;
    private CancellationTokenSource? _startup;
    private string _status = "";

    public ModelTranslationService(Action statusChanged, Action<TranslationProvider, AppSettings>? providerWorked = null)
    {
        _statusChanged = statusChanged;
        _providerWorked = providerWorked;
    }

    public string Status
    {
        get { lock (_lock) return _status; }
    }

    public bool Supports(TranslationDirection direction) => Volatile.Read(ref _engine).Supports(direction);

    public async Task<TranslationResult?> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var ready = Volatile.Read(ref _ready);
        // A candidate that settles while the local model is loading waits for it instead of failing.
        if (!await ready.WaitAsync(cancellationToken))
        {
            return null;
        }
        var engine = Volatile.Read(ref _engine);
        var applied = Volatile.Read(ref _applied);
        try
        {
            var result = await engine.TranslateAsync(request, cancellationToken);
            // Only credit the configuration that actually answered: a settings change during the
            // request swaps both the engine and the snapshot.
            if (result is not null && applied is not null
                && ReferenceEquals(Volatile.Read(ref _engine), engine)
                && ReferenceEquals(Volatile.Read(ref _applied), applied))
            {
                ReportWorking(engine, applied);
            }
            return result;
        }
        catch (TranslationEngineException error)
        {
            // Runtime failures are silent misses (the HUD hides). The reason is shown in
            // settings only; the log records no candidate text.
            Log.Write("model request failed");
            SetStatus($"上次请求失败：{error.Message}");
            return null;
        }
    }

    /// <summary>Marks the engine that answered as verified, once per engine configuration.</summary>
    private void ReportWorking(ITranslationEngine engine, Applied applied)
    {
        var provider = engine is FallbackTranslationEngine { LastUsedFallback: true }
            ? TranslationProvider.Ollama
            : applied.Primary;
        var bit = 1 << (int)provider;
        if (provider == TranslationProvider.None || (Interlocked.Or(ref _reportedWorking, bit) & bit) != 0)
        {
            return;
        }
        _providerWorked?.Invoke(provider, applied.Settings);
    }

    /// <summary>
    /// Rebuilds an online engine even when its settings are unchanged, so a changed Windows
    /// proxy takes effect. A local server is left running.
    /// </summary>
    public void Reload(AppSettings settings)
    {
        if (settings.Provider.IsRemote())
        {
            lock (_lock)
            {
                _configKey = null;
            }
        }
        Apply(settings);
    }

    /// <summary>Applies the model part of the settings; cheap when nothing relevant changed.</summary>
    public void Apply(AppSettings settings)
    {
        var key = ConfigKey(settings);
        lock (_lock)
        {
            // Same settings again is a no-op, except that a managed server that failed to start
            // or has exited is retried (e.g. after freeing its port).
            var managedDown = settings.Provider == TranslationProvider.LocalLlama
                && !string.IsNullOrWhiteSpace(settings.LlamaServerPath)
                && (!_llama.IsRunning || _ready is { IsCompleted: true, Result: false });
            if (key == _configKey && !managedDown)
            {
                return;
            }
            _configKey = key;
        }
        _startup?.Cancel();
        _startup = null;

        var provider = settings.Provider;
        var primary = provider;
        Interlocked.Exchange(ref _reportedWorking, 0);
        if (provider != TranslationProvider.LocalLlama || string.IsNullOrWhiteSpace(settings.LlamaServerPath))
        {
            _llama.Stop();
        }

        var (engine, status) = Build(settings, out var startLocalServer);
        if (!startLocalServer)
        {
            Volatile.Write(ref _ready, Task.FromResult(true));
            ChatCompletionTranslationEngine? warm = provider == TranslationProvider.Ollama ? engine as ChatCompletionTranslationEngine : null;
            if (HasFallback(settings) && engine is ChatCompletionTranslationEngine or UnavailableTranslationEngine)
            {
                var (backup, backupStatus) = Build(FallbackSettings(settings), out _);
                if (backup is ChatCompletionTranslationEngine ollama && engine is UnavailableTranslationEngine)
                {
                    // The online provider can't even be built (e.g. a key DPAPI can't decrypt):
                    // go straight to the local backup instead of showing nothing.
                    engine = ollama;
                    status = $"在线模型不可用（{status}），已改用本地 Ollama";
                    primary = TranslationProvider.Ollama;
                    warm = ollama;
                }
                else if (backup is ChatCompletionTranslationEngine local)
                {
                    engine = new FallbackTranslationEngine(
                        engine,
                        local,
                        TimeSpan.FromSeconds(60),
                        reason => SetStatus($"在线模型不可用（{reason}），已改用本地 Ollama"));
                    status += " · 不可用时改用本地 Ollama";
                    warm = local;
                }
                else
                {
                    status += $" · 备用 Ollama 未启用：{backupStatus}";
                }
            }
            Volatile.Write(ref _applied, new Applied(primary, settings));
            Swap(engine);
            SetStatus(status);
            if (warm is not null)
            {
                WarmUp(warm, engine, settings.Target, status);
            }
            return;
        }

        var readiness = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _ready, readiness.Task);
        Volatile.Write(ref _applied, new Applied(primary, settings));
        Swap(engine);
        SetStatus(status);
        var port = settings.LlamaPort;
        var error = _llama.Start(settings.LlamaServerPath.Trim(), settings.LlamaModelPath.Trim(), port);
        if (error is not null)
        {
            readiness.TrySetResult(false);
            SetStatus(error);
            return;
        }
        var cts = new CancellationTokenSource();
        _startup = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                var failure = await _llama.WaitReadyAsync(port, TimeSpan.FromMinutes(3), cts.Token);
                readiness.TrySetResult(failure is null);
                if (!cts.IsCancellationRequested)
                {
                    SetStatus(failure ?? "本地模型已就绪");
                }
            }
            catch (OperationCanceledException)
            {
                readiness.TrySetResult(false);
            }
        });
    }

    /// <summary>Result of 测试连接: the text to show and which providers passed or failed.</summary>
    public sealed record TestReport(string Text, IReadOnlyDictionary<TranslationProvider, bool> Outcomes);

    /// <summary>Translates a sample sentence with the given (possibly unsaved) settings.</summary>
    public async Task<TestReport> TestAsync(AppSettings settings)
    {
        var outcomes = new Dictionary<TranslationProvider, bool>();
        if (settings.Provider == TranslationProvider.None)
        {
            return new TestReport("未选择翻译模型。", outcomes);
        }
        var (primary, primaryOk) = await TestOneAsync(settings);
        outcomes[settings.Provider] = primaryOk;
        if (!HasFallback(settings))
        {
            return new TestReport(primary, outcomes);
        }
        var (backup, backupOk) = await TestOneAsync(FallbackSettings(settings));
        outcomes[TranslationProvider.Ollama] = backupOk;
        return new TestReport($"{primary}\n备用本地 Ollama：{backup}", outcomes);
    }

    private async Task<(string Text, bool Ok)> TestOneAsync(AppSettings settings)
    {
        var (engine, status) = Build(settings, out var managed);
        if (managed && !await Volatile.Read(ref _ready))
        {
            (engine as IDisposable)?.Dispose();
            return ($"测试失败：{Status}", false);
        }
        if (engine is not ChatCompletionTranslationEngine chat)
        {
            return (status, false);
        }
        using (chat)
        {
            try
            {
                var started = DateTime.UtcNow;
                var raw = await chat.CompleteAsync(SampleSentence, settings.Target, CancellationToken.None);
                var elapsed = (DateTime.UtcNow - started).TotalSeconds;
                var cleaned = LlmTranslationPrompt.Clean(raw, settings.Target);
                var route = SystemProxy.Describe(chat.Options.BaseUrl);
                return cleaned is null
                    ? ($"连接成功（{route}），但模型没有给出可用译文，请换一个模型试试。", false)
                    : ($"连接成功（{route}，{elapsed:0.0} 秒）：{SampleSentence} → {cleaned}", true);
            }
            catch (TranslationEngineException error)
            {
                return ($"测试失败（{SystemProxy.Describe(chat.Options.BaseUrl)}）：{error.Message}", false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The settings window must never crash on an odd server reply.
                return ($"测试失败：{error.GetType().Name}", false);
            }
        }
    }

    private static bool HasFallback(AppSettings settings) =>
        settings.Provider.IsRemote() && settings.FallbackProvider == TranslationProvider.Ollama;

    private static AppSettings FallbackSettings(AppSettings settings)
    {
        var copy = settings.Clone();
        copy.Provider = TranslationProvider.Ollama;
        copy.FallbackProvider = TranslationProvider.None;
        return copy;
    }

    private static (ITranslationEngine Engine, string Status) Build(AppSettings settings, out bool startLocalServer)
    {
        startLocalServer = false;
        var provider = settings.Provider;
        switch (provider)
        {
            case TranslationProvider.None:
                return (UnavailableTranslationEngine.Instance, "");
            case TranslationProvider.LocalLlama:
            {
                string url;
                string status;
                if (!string.IsNullOrWhiteSpace(settings.LlamaServerPath))
                {
                    url = TranslationProviders.LocalUrl(settings.LlamaPort);
                    startLocalServer = true;
                    status = "本地模型加载中…";
                }
                else
                {
                    url = string.IsNullOrWhiteSpace(settings.LlamaExternalUrl)
                        ? "http://127.0.0.1:8080/v1"
                        : settings.LlamaExternalUrl.Trim();
                    status = $"使用已运行的本地服务 {url}";
                }
                // The local option must never send candidates off this computer.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsLoopback)
                {
                    startLocalServer = false;
                    return (UnavailableTranslationEngine.Instance, "本地服务地址必须指向本机（127.0.0.1 或 localhost）");
                }
                // Ollama and LM Studio resolve the model by name; llama-server ignores it.
                var localModel = startLocalServer ? "" : settings.Endpoint(provider).Model;
                var options = TranslationProviders.Options(provider, uri, localModel, null);
                return (new ChatCompletionTranslationEngine(options), status);
            }
            default:
            {
                var endpoint = settings.Endpoint(provider);
                var baseUrl = string.IsNullOrWhiteSpace(endpoint.BaseUrl) ? provider.DefaultBaseUrl() : endpoint.BaseUrl.Trim();
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
                {
                    return (UnavailableTranslationEngine.Instance, "服务地址无效");
                }
                if (provider == TranslationProvider.Ollama && !uri.IsLoopback)
                {
                    // The local option must never send candidates off this computer.
                    return (UnavailableTranslationEngine.Instance, "Ollama 地址必须指向本机（127.0.0.1 或 localhost）");
                }
                if (uri.Scheme == "http" && !uri.IsLoopback)
                {
                    return (UnavailableTranslationEngine.Instance, "为保护 API Key，远程服务必须使用 https");
                }
                var apiKey = SecretProtector.Unprotect(endpoint.ProtectedApiKey);
                // Every off-device service needs an explicit key; only a loopback custom server may run without one.
                if (apiKey.Length == 0 && (provider.NeedsApiKey() || !uri.IsLoopback))
                {
                    return (UnavailableTranslationEngine.Instance, "请填写 API Key");
                }
                var model = string.IsNullOrWhiteSpace(endpoint.Model) ? provider.DefaultModel() : endpoint.Model;
                if (string.IsNullOrWhiteSpace(model))
                {
                    return (UnavailableTranslationEngine.Instance, "请填写模型名称");
                }
                var options = TranslationProviders.Options(provider, uri, model, apiKey);
                if (HasFallback(settings))
                {
                    // With a local fallback, give up on a slow online service sooner.
                    options = options with { Timeout = TimeSpan.FromSeconds(8) };
                }
                return (new ChatCompletionTranslationEngine(options), $"已启用 {provider.DisplayName()}（{uri.Host}）");
            }
        }
    }

    /// <summary>Loads the Ollama model in the background so the first real candidate is fast.</summary>
    private void WarmUp(ChatCompletionTranslationEngine engine, ITranslationEngine owner, TranslationTarget target, string readyStatus)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await engine.CompleteAsync("你好", target, CancellationToken.None);
                if (ReferenceEquals(Volatile.Read(ref _engine), owner))
                {
                    SetStatus($"{readyStatus} · 模型已加载");
                }
            }
            catch (TranslationEngineException error)
            {
                if (ReferenceEquals(Volatile.Read(ref _engine), owner))
                {
                    SetStatus($"Ollama 未就绪：{error.Message}。请确认 Ollama 正在运行，并已执行 ollama pull {engine.Options.Model}");
                }
            }
            catch (Exception)
            {
                // Disposed because settings changed again; nothing to report.
            }
        });
    }

    private void Swap(ITranslationEngine engine)
    {
        var previous = Interlocked.Exchange(ref _engine, engine);
        if (previous is IDisposable disposable)
        {
            // Let requests already in flight finish before the client goes away.
            _ = Task.Delay(TimeSpan.FromSeconds(40)).ContinueWith(_ => disposable.Dispose(), TaskScheduler.Default);
        }
    }

    private void SetStatus(string status)
    {
        lock (_lock)
        {
            if (_status == status)
            {
                return;
            }
            _status = status;
        }
        _statusChanged();
    }

    internal static string ConfigKey(AppSettings s)
    {
        var endpoint = s.Endpoint(s.Provider);
        return string.Join('\u001f',
            s.Provider,
            s.LlamaServerPath.Trim(),
            s.LlamaModelPath.Trim(),
            s.LlamaPort,
            s.LlamaExternalUrl.Trim(),
            s.Endpoint(TranslationProvider.LocalLlama).Model.Trim(),
            s.FallbackProvider,
            s.Endpoint(TranslationProvider.Ollama).BaseUrl.Trim(),
            s.Endpoint(TranslationProvider.Ollama).Model.Trim(),
            endpoint.BaseUrl.Trim(),
            endpoint.Model.Trim(),
            endpoint.ProtectedApiKey);
    }

    public void Dispose()
    {
        _startup?.Cancel();
        Swap(UnavailableTranslationEngine.Instance);
        _llama.Dispose();
    }
}
