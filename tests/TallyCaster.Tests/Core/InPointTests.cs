using TallyCaster.Core;

namespace TallyCaster.Tests.Core;

public sealed class InPointTests
{
    [Theory]
    [InlineData("0:00", 0)]
    [InlineData("2:35", 155)]
    [InlineData(" 12:05 ", 725)]
    [InlineData("120:00", 7200)]
    public void TryParse_AcceptsHalfWidthMinutesSeconds(string text, int seconds)
    {
        Assert.Equal(InPointError.None, InPoint.TryParse(text, out var value));
        Assert.Equal(TimeSpan.FromSeconds(seconds), value);
    }

    [Theory]
    [InlineData("", InPointError.Empty)]
    [InlineData(null, InPointError.Empty)]
    [InlineData("1:60", InPointError.SecondsOutOfRange)]
    [InlineData("-0:01", InPointError.Negative)]
    [InlineData("2:5", InPointError.Format)]
    [InlineData("2:355", InPointError.Format)]
    [InlineData("155", InPointError.Format)]
    [InlineData(":35", InPointError.Format)]
    [InlineData("1:02:03", InPointError.Format)]
    [InlineData("２:３５", InPointError.Format)]
    [InlineData("2:35.5", InPointError.Format)]
    [InlineData("1234567:00", InPointError.Format)]
    public void TryParse_RejectsInvalidInput(string? text, InPointError expected)
    {
        Assert.Equal(expected, InPoint.TryParse(text, out _));
    }

    [Theory]
    [InlineData(0, InPointError.None)]
    [InlineData(299, InPointError.None)]
    [InlineData(300, InPointError.AtOrBeyondEnd)]
    [InlineData(-1, InPointError.Negative)]
    public void Validate_ChecksAgainstDuration(int seconds, InPointError expected)
    {
        Assert.Equal(expected, InPoint.Validate(TimeSpan.FromSeconds(seconds), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void TimeFormat_IsCultureIndependent()
    {
        var value = TimeSpan.FromMilliseconds(155_519);

        Assert.Equal("2:35", TimeFormat.MinutesSeconds(value));
        Assert.Equal("2:35.519", TimeFormat.WithMilliseconds(value));
        Assert.Equal("61:01", TimeFormat.MinutesSeconds(TimeSpan.FromSeconds(3661)));
    }
}
