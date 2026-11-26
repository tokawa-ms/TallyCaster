using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using TallyCaster.App.Localization;
using TallyCaster.App.Resources;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.Tests.App;

public sealed partial class LocalizationTests
{
    private static Dictionary<string, string> Entries(string culture)
    {
        // tryParents: false reads only this culture's dictionary; for "ja" that is the satellite assembly.
        ResourceSet set = Strings.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture}'.");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex Placeholder();

    private static SortedSet<string> Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Groups[1].Value)];

    [Fact]
    public void Japanese_HasExactlyTheEnglishKeys()
    {
        var english = Entries("");
        var japanese = Entries("ja");

        Assert.Empty(english.Keys.Except(japanese.Keys));
        Assert.Empty(japanese.Keys.Except(english.Keys));
    }

    [Fact]
    public void Japanese_UsesTheSamePlaceholders()
    {
        var english = Entries("");
        var japanese = Entries("ja");

        var mismatched = english
            .Where(e => japanese.TryGetValue(e.Key, out var ja) && !Placeholders(e.Value).SetEquals(Placeholders(ja)))
            .Select(e => e.Key)
            .ToList();
        Assert.Empty(mismatched);
    }

    [Fact]
    public void EveryDescribedEnumValue_HasText()
    {
        var english = Entries("");
        IEnumerable<string> keys =
        [
            .. Enum.GetNames<MediaError>().Select(n => "MediaError_" + n),
            .. Enum.GetNames<OutputError>().Select(n => "OutputError_" + n),
            .. Enum.GetNames<IngestTargetError>().Select(n => "IngestTargetError_" + n),
            .. Enum.GetNames<InPointError>().Select(n => "InPointError_" + n),
            .. Enum.GetNames<ProgramState>().Select(n => "State_" + n),
            .. Enum.GetNames<EngineHealth>().Select(n => "EngineHealth_" + n),
        ];

        var missing = keys.Where(k => !english.ContainsKey(k)).ToList();
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("ja-JP", "送出")]
    [InlineData("ja", "送出")]
    [InlineData("en-US", "Take")]
    [InlineData("en-GB", "Take")]
    [InlineData("fr-FR", "Take")]
    public void UiCulture_FallsBackToItsLanguageThenEnglish(string culture, string expected)
    {
        using var scope = CultureScope.Use(culture);

        Assert.Equal(expected, UiText.Get("Action_Take"));
    }

    [Theory]
    [InlineData("en-US", "4,256 kbps")]
    [InlineData("ja-JP", "4,256 kbps")]
    [InlineData("de-DE", "4.256 kbps")]
    public void Kbps_UsesRegionalDigitGrouping(string culture, string expected)
    {
        using var scope = CultureScope.Use(culture);

        Assert.Equal(expected, UiText.Kbps(4256));
    }
}
