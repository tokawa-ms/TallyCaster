using System.Globalization;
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

    /// <summary>Use the Windows display language at startup, not the regional number format.</summary>
    public static string DefaultUiLanguage => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "ja" : "en";

    public OutputQuality Load() => Load(out _);

    public OutputQuality Load(out string? stillImagePath) => Load(out stillImagePath, out _);

    public OutputQuality Load(out string? stillImagePath, out string uiLanguage)
    {
        var data = ReadSettings();
        stillImagePath = data?.StillImagePath;
        uiLanguage = data?.UiLanguage ?? DefaultUiLanguage;
        return OutputQuality.TryRestore(data?.VideoBitrateKbps, data?.AudioBitrateKbps, out _);
    }

    private SettingsData? ReadSettings()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;

            var data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath), JsonOptions);
            return data is { UiLanguage: not (null or "ja" or "en") } ? data with { UiLanguage = null } : data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(OutputQuality quality)
    {
        var data = ReadSettings();
        Save(quality, data?.StillImagePath, data?.UiLanguage);
    }

    public void Save(OutputQuality quality, string? stillImagePath) =>
        Save(quality, stillImagePath, ReadSettings()?.UiLanguage);

    public void Save(OutputQuality quality, string? stillImagePath, string? uiLanguage)
    {
        if (uiLanguage is not (null or "ja" or "en")) throw new ArgumentOutOfRangeException(nameof(uiLanguage));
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
        [property: JsonPropertyName("uiLanguage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UiLanguage);
}
