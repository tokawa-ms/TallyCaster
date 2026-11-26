using System.Text.Json;
using System.Text.Json.Serialization;

namespace TallyCaster.Core;

/// <summary>
/// Persists only the output bitrates to <c>%LOCALAPPDATA%\TallyCaster\settings.json</c>.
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

    public OutputQuality Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return OutputQuality.Default;
            }

            var data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath), JsonOptions);
            return OutputQuality.TryRestore(data?.VideoBitrateKbps, data?.AudioBitrateKbps, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return OutputQuality.Default;
        }
    }

    public void Save(OutputQuality quality)
    {
        if (!quality.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(quality));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var json = JsonSerializer.Serialize(new SettingsData(quality.VideoKbps, quality.AudioKbps), JsonOptions);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, FilePath, overwrite: true);
    }

    private sealed record SettingsData(
        [property: JsonPropertyName("videoBitrateKbps")] int? VideoBitrateKbps,
        [property: JsonPropertyName("audioBitrateKbps")] int? AudioBitrateKbps);
}
