using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glint.Core;
using Glint.Inference;

namespace Glint.App;

/// <summary>User preferences persisted to %APPDATA%\Glint\settings.json.</summary>
public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public string TargetLanguage { get; set; } = TranslationTarget.English.Code();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslationMode Mode { get; set; } = TranslationMode.DictionaryFirst;

    public int MaxOptions { get; set; } = 4;
    public bool ShowPartsOfSpeech { get; set; } = true;

    /// <summary>Clicking a translation in the HUD replaces the pinyin being typed with it.</summary>
    public bool ClickToInsert { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HudPositionPreference Position { get; set; } = HudPositionPreference.Auto;

    public int DwellMilliseconds { get; set; } = 100;
    public double FontSize { get; set; } = 14;
    public bool FirstRunCompleted { get; set; }

    /// <summary>Model used for sentences and anything the dictionaries do not cover.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslationProvider Provider { get; set; } = TranslationProvider.None;

    /// <summary>Used when an online provider fails or times out; only None or Ollama.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslationProvider FallbackProvider { get; set; } = TranslationProvider.None;

    public string LlamaServerPath { get; set; } = "";
    public string LlamaModelPath { get; set; } = "";
    public int LlamaPort { get; set; } = TranslationProviders.DefaultLlamaPort;

    /// <summary>Used when no llama-server.exe is configured: a server the user already runs.</summary>
    public string LlamaExternalUrl { get; set; } = "";

    /// <summary>Per-provider endpoint, keyed by provider name. API keys are DPAPI-protected.</summary>
    public Dictionary<string, RemoteEndpoint> Endpoints { get; set; } = new();

    /// <summary>The saved endpoint, or the provider defaults. Read-only: never mutates settings.</summary>
    public RemoteEndpoint Endpoint(TranslationProvider provider) =>
        Endpoints.TryGetValue(provider.ToString(), out var endpoint)
            ? endpoint
            : new RemoteEndpoint { BaseUrl = provider.DefaultBaseUrl(), Model = provider.DefaultModel() };

    /// <summary>Provider name → fingerprint of the configuration that last passed a test or translated.</summary>
    public Dictionary<string, string> VerifiedProviders { get; set; } = new();

    /// <summary>Changes whenever any field that affects this provider's connection changes.</summary>
    public string Fingerprint(TranslationProvider provider)
    {
        var endpoint = Endpoint(provider);
        var parts = provider == TranslationProvider.LocalLlama
            ? new[] { LlamaServerPath.Trim(), LlamaModelPath.Trim(), LlamaPort.ToString(), LlamaExternalUrl.Trim(), endpoint.Model.Trim() }
            : new[] { endpoint.BaseUrl.Trim(), endpoint.Model.Trim(), endpoint.ProtectedApiKey };
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(provider + "\u001f" + string.Join('\u001f', parts)));
        return Convert.ToHexString(bytes, 0, 12);
    }

    public bool IsConfigured(TranslationProvider provider)
    {
        var saved = Endpoints.TryGetValue(provider.ToString(), out var endpoint);
        return provider switch
        {
            TranslationProvider.None => true,
            TranslationProvider.LocalLlama =>
                (LlamaServerPath.Trim().Length > 0 && LlamaModelPath.Trim().Length > 0) || LlamaExternalUrl.Trim().Length > 0,
            TranslationProvider.Ollama => saved,
            TranslationProvider.Custom => saved && endpoint!.BaseUrl.Trim().Length > 0 && endpoint.Model.Trim().Length > 0,
            _ => saved && endpoint!.ProtectedApiKey.Length > 0,
        };
    }

    public ProviderState State(TranslationProvider provider) =>
        provider == TranslationProvider.None ? ProviderState.Configured
        : VerifiedProviders.TryGetValue(provider.ToString(), out var fingerprint) && fingerprint == Fingerprint(provider) ? ProviderState.Verified
        : IsConfigured(provider) ? ProviderState.Configured
        : ProviderState.NotConfigured;

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Options), Options) ?? new AppSettings();

    [JsonIgnore]
    public TranslationTarget Target =>
        TranslationTargetExtensions.FromCode(TargetLanguage) ?? TranslationTarget.English;

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glint");

    private static string FilePath => Path.Combine(Directory, "settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options);
                if (settings is not null)
                {
                    settings.Sanitize();
                    return settings;
                }
            }
        }
        catch (Exception)
        {
            // Corrupt settings fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Sanitize();
        System.IO.Directory.CreateDirectory(Directory);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, FilePath, overwrite: true);
    }

    private void Sanitize()
    {
        MaxOptions = Math.Clamp(MaxOptions, 1, 9);
        DwellMilliseconds = Math.Clamp(DwellMilliseconds, 0, 1000);
        FontSize = Math.Clamp(FontSize, 11, 24);
        LlamaPort = Math.Clamp(LlamaPort, 1024, 65535);
        Endpoints ??= new();
        VerifiedProviders ??= new();
        if (!Enum.IsDefined(Provider))
        {
            Provider = TranslationProvider.None;
        }
        if (FallbackProvider != TranslationProvider.Ollama)
        {
            FallbackProvider = TranslationProvider.None;
        }
        if (TranslationTargetExtensions.FromCode(TargetLanguage) is null)
        {
            TargetLanguage = TranslationTarget.English.Code();
        }
    }
}

public sealed class RemoteEndpoint
{
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";

    /// <summary>DPAPI ciphertext (current Windows user only); never the plain key.</summary>
    public string ProtectedApiKey { get; set; } = "";
}

public enum ProviderState
{
    NotConfigured,
    Configured,
    Verified,
}

public static class ProviderStateExtensions
{
    public static string Label(this ProviderState state) => state switch
    {
        ProviderState.Verified => "✓ 已验证可用",
        ProviderState.Configured => "已配置，未测试",
        _ => "未配置",
    };
}
