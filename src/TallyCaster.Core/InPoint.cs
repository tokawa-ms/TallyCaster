using System.Globalization;

namespace TallyCaster.Core;

public enum InPointError
{
    None,
    Empty,
    Format,
    SecondsOutOfRange,
    Negative,
    AtOrBeyondEnd,
    NoFrameAfter,
}

/// <summary>
/// Parses and validates the start position typed as half-width <c>m:ss</c> (REQ-004).
/// </summary>
public static class InPoint
{
    public static InPointError TryParse(string? text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        var s = text?.Trim();
        if (string.IsNullOrEmpty(s))
        {
            return InPointError.Empty;
        }

        if (s[0] == '-')
        {
            return InPointError.Negative;
        }

        var colon = s.IndexOf(':');
        if (colon <= 0 || colon != s.LastIndexOf(':'))
        {
            return InPointError.Format;
        }

        var minutesText = s[..colon];
        var secondsText = s[(colon + 1)..];
        // char.IsDigit accepts full-width and other Unicode digits; the contract is ASCII only.
        if (!IsAsciiDigits(minutesText) || !IsAsciiDigits(secondsText) || secondsText.Length != 2 || minutesText.Length > 6)
        {
            return InPointError.Format;
        }

        var minutes = int.Parse(minutesText, NumberStyles.None, CultureInfo.InvariantCulture);
        var seconds = int.Parse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture);
        if (seconds > 59)
        {
            return InPointError.SecondsOutOfRange;
        }

        value = TimeSpan.FromSeconds(minutes * 60L + seconds);
        return InPointError.None;
    }

    public static InPointError Validate(TimeSpan value, TimeSpan duration)
    {
        if (value < TimeSpan.Zero)
        {
            return InPointError.Negative;
        }

        return value >= duration ? InPointError.AtOrBeyondEnd : InPointError.None;
    }

    private static bool IsAsciiDigits(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);
}

/// <summary>Language-independent time formats used on screen.</summary>
public static class TimeFormat
{
    /// <summary>Formats as <c>m:ss</c>, truncating fractions so the value matches what the user can type.</summary>
    public static string MinutesSeconds(TimeSpan value)
    {
        var negative = value < TimeSpan.Zero;
        var total = (long)Math.Floor(Math.Abs(value.TotalSeconds));
        var text = string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
        return negative ? "-" + text : text;
    }

    /// <summary>Formats as <c>m:ss.fff</c> for preview positions.</summary>
    public static string WithMilliseconds(TimeSpan value)
    {
        var ticks = Math.Max(0, value.Ticks);
        var totalMs = ticks / TimeSpan.TicksPerMillisecond;
        var seconds = totalMs / 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}.{totalMs % 1000:000}");
    }
}
