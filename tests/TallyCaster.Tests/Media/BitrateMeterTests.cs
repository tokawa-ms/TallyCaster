using TallyCaster.Media;

namespace TallyCaster.Tests.Media;

public sealed class BitrateMeterTests
{
    [Fact]
    public void Kbps_IsNullUntilTenSecondsOfFramesArrive()
    {
        BitrateMeter meter = new();
        for (int i = 0; i < 299; i++)
        {
            meter.AddFrame(8_333);
        }

        Assert.Null(meter.Kbps);

        meter.AddFrame(8_333);
        Assert.Equal(2_000, meter.Kbps);
    }

    [Fact]
    public void Kbps_FollowsTheLastTenSeconds()
    {
        BitrateMeter meter = new();
        for (int i = 0; i < 300; i++)
        {
            meter.AddFrame(12_500); // 3,000 kbps
        }

        for (int i = 0; i < 150; i++)
        {
            meter.AddFrame(0);
        }

        Assert.Equal(1_500, meter.Kbps);

        for (int i = 0; i < 150; i++)
        {
            meter.AddFrame(0);
        }

        Assert.Equal(0, meter.Kbps);
    }

    [Fact]
    public void Kbps_CountsKeyframeBurstsAcrossTheWindow()
    {
        // A 60-frame GOP: one 86,980-byte keyframe and 59 P frames of 7,000 bytes = 8,333 bytes a frame on average.
        BitrateMeter meter = new();
        for (int i = 0; i < 600; i++)
        {
            meter.AddFrame(i % 60 == 0 ? 86_980 : 7_000);
        }

        Assert.InRange(meter.Kbps!.Value, 1_990, 2_010);
    }

    [Theory]
    [InlineData(null, 2000, false)]
    [InlineData(1500, 2000, false)]
    [InlineData(2300, 2000, false)]
    [InlineData(2301, 2000, true)]
    [InlineData(1150, 1000, false)]
    [InlineData(1200, 1000, true)]
    public void IsAboveTarget_WarnsOnlyAbove115Percent(int? measured, int target, bool expected) =>
        Assert.Equal(expected, BitrateMeter.IsAboveTarget(measured, target));

    [Fact]
    public void AddFrame_RejectsNegativeSizes() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitrateMeter().AddFrame(-1));
}
