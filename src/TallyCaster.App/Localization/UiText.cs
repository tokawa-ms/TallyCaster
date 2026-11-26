using System.Globalization;
using TallyCaster.App.Resources;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.Localization;

/// <summary>
/// Looks up UI text by stable key (PAT-002). The resource manager resolves the UI culture, then its parent
/// (ja-JP → ja), then the neutral English dictionary, so a key missing from a translation shows in English.
/// Numbers use <see cref="CultureInfo.CurrentCulture"/>; file names, URLs and m:ss times are passed in untranslated.
/// </summary>
public static class UiText
{
    public static string Get(string key) => Strings.ResourceManager.GetString(key, Strings.Culture) ?? key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    public static string Describe(MediaError error) => Get("MediaError_" + error);

    public static string Describe(OutputError error) => Get("OutputError_" + error);

    public static string Describe(IngestTargetError error) => Get("IngestTargetError_" + error);

    /// <summary>Describes an in-point error. <paramref name="duration"/> fills the message for <see cref="InPointError.AtOrBeyondEnd"/>.</summary>
    public static string Describe(InPointError error, TimeSpan duration) =>
        Format("InPointError_" + error, TimeFormat.MinutesSeconds(duration));

    public static string Describe(ProgramState state) => Get("State_" + state);

    public static string Describe(EngineHealth health) => Get("EngineHealth_" + health);

    /// <summary>Formats a bitrate as "2,000 kbps" with the regional digit grouping. The unit is not translated.</summary>
    public static string Kbps(int value) => Number(value) + " kbps";

    public static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
