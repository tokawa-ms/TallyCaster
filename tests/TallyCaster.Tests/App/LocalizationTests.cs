using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using TallyCaster.App.Localization;
using TallyCaster.App.Resources;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.Tests.App;

public sealed partial class LocalizationTests
{
    private static Dictionary<string, string> Entries(string culture)
    {
        // Read the actual satellite, not the neutral fallback.
        ResourceSet set = Strings.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture}'.");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex Placeholder();

    private static SortedSet<string> Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Groups[1].Value)];

    [Fact]
    public void English_HasExactlyTheJapaneseKeys()
    {
        var english = Entries("en");
        var japanese = Entries("");

        Assert.Empty(english.Keys.Except(japanese.Keys));
        Assert.Empty(japanese.Keys.Except(english.Keys));
    }

    [Fact]
    public void English_UsesTheSamePlaceholders()
    {
        var english = Entries("en");
        var japanese = Entries("");

        var mismatched = english
            .Where(e => japanese.TryGetValue(e.Key, out var ja) && !Placeholders(e.Value).SetEquals(Placeholders(ja)))
            .Select(e => e.Key)
            .ToList();
        Assert.Empty(mismatched);
    }

    [Fact]
    public void EveryDescribedEnumValue_HasText()
    {
        var english = Entries("en");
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
    [InlineData("fr-FR", "送出")]
    public void UiCulture_FallsBackToItsLanguageThenJapanese(string culture, string expected)
    {
        using var scope = CultureScope.Use(culture);

        Assert.Equal(expected, UiText.Get("Action_Take"));
    }

    [Theory]
    [InlineData("ja-JP", "en-US", "ja")]
    [InlineData("ja", "fr-FR", "ja")]
    [InlineData("en-US", "ja-JP", "en")]
    [InlineData("fr-FR", "ja-JP", "en")]
    [InlineData("zh-CN", "en-US", "en")]
    public async Task FirstRun_UsesWindowsDisplayLanguageNotRegionalFormat(string display, string format, string expected)
    {
        using var scope = CultureScope.Use(format);
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(display);
        await using var app = new AppHarness();

        app.Store.Load(out _, out string language);
        Assert.Equal(expected, language);
        Assert.Equal(expected, app.Settings.UiLanguage);
        Assert.Equal(format, CultureInfo.CurrentCulture.Name);
    }

    [Theory]
    [InlineData("ja-JP", """{"uiLanguage":"en"}""", "en")]
    [InlineData("en-GB", """{"uiLanguage":"ja"}""", "ja")]
    [InlineData("de-DE", """{"videoBitrateKbps":1500}""", "en")]
    [InlineData("ko-KR", """{"uiLanguage":"fr"}""", "en")]
    [InlineData("fr-FR", "not json", "en")]
    public async Task Startup_PrefersValidSavedLanguageOtherwiseUsesDisplayLanguage(string display, string json, string expected)
    {
        using var scope = CultureScope.Use(display);
        await using var app = new AppHarness();
        Directory.CreateDirectory(Path.GetDirectoryName(app.Store.FilePath)!);
        File.WriteAllText(app.Store.FilePath, json);

        app.Store.Load(out _, out string language);

        Assert.Equal(expected, language);
    }

    [Fact]
    public async Task SavingQuality_DoesNotPinTheAutomaticLanguage()
    {
        using var scope = CultureScope.Use("ja-JP");
        await using var app = new AppHarness();
        app.Settings.SelectedVideo = app.Settings.VideoChoices[0];

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
        var quality = new SettingsStore(app.Store.FilePath).Load(out _, out string language);

        Assert.Equal("en", language);
        Assert.Equal(app.Settings.Quality, quality);
    }

    [Fact]
    public async Task LanguageChange_UpdatesDetachedMenuWithoutReopeningWindow()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var culture = CultureScope.Use("ja");
                var item = new MenuItem();
                item.SetBinding(HeaderedItemsControl.HeaderProperty, new LocalizedExtension("Playlist_EditStart"));
                Assert.Equal("開始位置を変更…", item.Header);

                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
                LocalizedExtension.Refresh();
                Assert.Equal("Change start position…", item.Header);
                done.SetResult();
            }
            catch (Exception error)
            {
                done.SetException(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task SwitchLanguage_RefreshesExistingItemsAndSettingsWithoutChangingTheShow()
    {
        using var culture = CultureScope.Use("ja-JP");
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        await app.Main.Pool.AddAsync([@"C:\media\test.mp4"]);
        var item = Assert.Single(app.Main.Pool.Items);
        await app.Main.Playlist.EnqueueAsync(item.Asset!, TimeSpan.FromSeconds(5));
        var head = Assert.Single(app.Main.Playlist.Items);
        var destination = app.Settings.AppliedTarget;
        app.Settings.LanguageChanged += code =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
            app.Main.RefreshLanguage();
        };

        Assert.Equal("使用可", item.StatusText);
        app.Settings.UiLanguage = "en";
        Assert.Equal("Available", item.StatusText);
        Assert.Contains("Ready to send", app.Main.Cue.StateText, StringComparison.Ordinal);
        Assert.StartsWith("Applied:", app.Settings.AppliedText, StringComparison.Ordinal);
        app.Settings.SelectedVideo = app.Settings.VideoChoices[0];
        app.Store.Load(out _, out var saved);
        Assert.Equal("en", saved);
        app.Settings.UiLanguage = "ja";
        Assert.Equal("使用可", item.StatusText);
        Assert.Same(head, Assert.Single(app.Main.Playlist.Items));
        Assert.Same(destination, app.Settings.AppliedTarget);
        Assert.Empty(app.Engine.Sessions);
        Assert.DoesNotContain("dummy-key", File.ReadAllText(app.Store.FilePath), StringComparison.Ordinal);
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
