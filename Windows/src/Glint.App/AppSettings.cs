using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glint.Core;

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

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HudPositionPreference Position { get; set; } = HudPositionPreference.Auto;

    public int DwellMilliseconds { get; set; } = 100;
    public double FontSize { get; set; } = 14;
    public bool FirstRunCompleted { get; set; }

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
        if (TranslationTargetExtensions.FromCode(TargetLanguage) is null)
        {
            TargetLanguage = TranslationTarget.English.Code();
        }
    }
}
