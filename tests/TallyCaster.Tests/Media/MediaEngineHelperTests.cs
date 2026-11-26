using TallyCaster.Media;

namespace TallyCaster.Tests.Media;

public sealed class MediaEngineHelperTests
{
    [Theory]
    [InlineData(@"\\server\share\clip.mp4", true)]
    [InlineData(@"\\?\UNC\server\share\clip.mp4", true)]
    [InlineData("//server/share/clip.mp4", true)]
    [InlineData("https://example.test/clip.mp4", true)]
    [InlineData(@"\\?\C:\clips\clip.mp4", false)]
    [InlineData(@"C:\clips\clip.mp4", false)]
    [InlineData("clip.mp4", false)]
    public void IsNetworkPath_RejectsSharesAndUrls(string path, bool expected) =>
        Assert.Equal(expected, MediaEngine.IsNetworkPath(path));

    [Theory]
    [InlineData(66, "Baseline")]
    [InlineData(77, "Main")]
    [InlineData(100, "High")]
    [InlineData(256, "Constrained Baseline")]
    [InlineData(0, "")]
    public void ProfileName_MapsMediaFoundationProfiles(int profile, string expected) =>
        Assert.Equal(expected, MediaEngine.ProfileName(profile));
}
