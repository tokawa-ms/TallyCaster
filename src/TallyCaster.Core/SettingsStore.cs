using System.Text.Json;
using System.Text.Json.Serialization;

namespace TallyCaster.Core;

/// <summary>
/// Persists the output bitrates, optional still image path and display language to <c>%LOCALAPPDATA%\TallyCaster\settings.json</c>.
/// The server URL and stream key are never written (SEC-001).
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsStore(string? path = null)
    {
        FilePath = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TallyCaster",
            "settings.json");
    }

    public string FilePath { get; }

    public OutputQuality Load() => Load(out _);

    public OutputQuality Load(out string? stillImagePath) => Load(out stillImagePath, out _);

    public OutputQuality Load(out string? stillImagePath, out string uiLanguage)
    {
        stillImagePath = null;
        uiLanguage = "ja";
        try
        {
            if (!File.Exists(FilePath))
            {
                return OutputQuality.Default;
            }

            var data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath), JsonOptions);
            stillImagePath = data?.StillImagePath;
            if (data?.UiLanguage == "en") uiLanguage = "en";
            return OutputQuality.TryRestore(data?.VideoBitrateKbps, data?.AudioBitrateKbps, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return OutputQuality.Default;
        }
    }

    public void Save(OutputQuality quality)
    {
        Load(out string? stillImagePath, out string language);
        Save(quality, stillImagePath, language);
    }

    public void Save(OutputQuality quality, string? stillImagePath)
    {
        Load(out _, out string language);
        Save(quality, stillImagePath, language);
    }

    public void Save(OutputQuality quality, string? stillImagePath, string uiLanguage)
    {
        if (uiLanguage is not ("ja" or "en")) throw new ArgumentOutOfRangeException(nameof(uiLanguage));
        if (!quality.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(quality));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var json = JsonSerializer.Serialize(new SettingsData(quality.VideoKbps, quality.AudioKbps, stillImagePath, uiLanguage), JsonOptions);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, FilePath, overwrite: true);
    }

    private sealed record SettingsData(
        [property: JsonPropertyName("videoBitrateKbps")] int? VideoBitrateKbps,
        [property: JsonPropertyName("audioBitrateKbps")] int? AudioBitrateKbps,
        [property: JsonPropertyName("stillImagePath")] string? StillImagePath,
        [property: JsonPropertyName("uiLanguage")] string? UiLanguage);
}
