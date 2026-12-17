using TallyCaster.Core;

namespace TallyCaster.Tests.Core;

public sealed class OutputQualityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TallyCasterTests", Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Choices_MatchReq009()
    {
        Assert.Equal([500, 750, 1000, 1500, 2000, 2500, 3000], OutputQuality.VideoChoices);
        Assert.Equal([96, 128, 160, 192], OutputQuality.AudioChoices);
        Assert.Equal(new OutputQuality(2000, 128), OutputQuality.Default);
    }

    [Theory]
    [InlineData(2000, 128, 4256)]
    [InlineData(3000, 192, 6384)]
    [InlineData(500, 96, 1192)]
    public void RecommendedUplink_IsTwiceTheTotal(int video, int audio, int expected)
    {
        Assert.Equal(expected, new OutputQuality(video, audio).RecommendedUplinkKbps);
    }

    [Theory]
    [InlineData(4000, 64, 2000, 128, true)]
    [InlineData(1500, 64, 1500, 128, true)]
    [InlineData(null, null, 2000, 128, true)]
    [InlineData(1500, 192, 1500, 192, false)]
    public void TryRestore_ReplacesValuesOutsideTheChoices(int? video, int? audio, int expectedVideo, int expectedAudio, bool corrected)
    {
        var quality = OutputQuality.TryRestore(video, audio, out var wasCorrected);

        Assert.Equal(new OutputQuality(expectedVideo, expectedAudio), quality);
        Assert.Equal(corrected, wasCorrected);
    }

    [Fact]
    public void SettingsStore_RoundTripsBitratesWithoutConnectionDetails()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.Equal(OutputQuality.Default, store.Load());

        store.Save(new OutputQuality(1500, 192));

        Assert.Equal(new OutputQuality(1500, 192), new SettingsStore(SettingsPath).Load());
        var json = File.ReadAllText(SettingsPath);
        Assert.Contains("\"videoBitrateKbps\": 1500", json, StringComparison.Ordinal);
        Assert.Contains("\"audioBitrateKbps\": 192", json, StringComparison.Ordinal);
        Assert.DoesNotContain("rtmp", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("key", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"uiLanguage":"fr"}""")]
    [InlineData("""{"videoBitrateKbps":1500,"stillImagePath":"still.png"}""")]
    public void SettingsStore_UsesJapaneseForFirstRunLegacyOrUnsupportedLanguage(string content)
    {
        var store = new SettingsStore(SettingsPath);
        store.Load(out _, out var first);
        Assert.Equal("ja", first);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, content);
        var quality = store.Load(out string? still, out var language);
        Assert.Equal("ja", language);
        store.Save(quality, still, "en");
        store.Save(new OutputQuality(1000, 128));
        store.Load(out var restoredStill, out var restoredLanguage);
        Assert.Equal(still, restoredStill);
        Assert.Equal("en", restoredLanguage);
    }

    [Theory]
    [InlineData("{\"videoBitrateKbps\": 4000, \"audioBitrateKbps\": 64}")]
    [InlineData("not json")]
    [InlineData("{\"videoBitrateKbps\": \"fast\"}")]
    public void SettingsStore_FallsBackToDefaultsForBadFiles(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, content);

        Assert.Equal(OutputQuality.Default, new SettingsStore(SettingsPath).Load());
    }
}
