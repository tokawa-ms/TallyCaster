using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.Media.Interop;

namespace TallyCaster.Tests.Media;

public sealed class ProgramFaderTests
{
    [Fact]
    public void TwoSecondRamp_ReachesNeutralBlackAndSilence_ThenRestoresTheUnmodifiedSource()
    {
        int uv = ProgramStill.Width * ProgramStill.Height;
        var source = new byte[NativeMethods.FrameBytes];
        source.AsSpan(0, uv).Fill(216);
        source.AsSpan(uv).Fill(88);
        short[] pcm = new short[NativeMethods.Channels * NativeMethods.SamplesPerFrame];
        var fader = new ProgramFader();
        EmergencyOutput black = new(null, true);

        (byte Y, byte U, short Left, short Right) Frame(EmergencyOutput request)
        {
            for (int i = 0; i < pcm.Length; i += 2)
            {
                pcm[i] = 30000;
                pcm[i + 1] = -30000;
            }
            var video = fader.Render(request, source, pcm);
            return (video[0], video[uv], pcm[^2], pcm[^1]);
        }

        Assert.Equal((216, 88, 30000, -30000), Frame(EmergencyOutput.Normal));
        for (int i = 0; i < 29; i++) Frame(black);
        Assert.Equal((116, 108, 15000, -15000), Frame(black));
        Assert.InRange(pcm[0], (short)15001, (short)15500); // Smooth within the stereo block.
        Assert.Equal((119, 107, 15500, -15500), Frame(EmergencyOutput.Normal)); // Reverse mid-fade.
        for (int i = 0; i < 30; i++) Frame(black);
        Assert.Equal((16, 128, 0, 0), Frame(black));
        Assert.Equal((16, 128, 0, 0), Frame(black));
        Assert.All(pcm, sample => Assert.Equal(0, sample));
        for (int i = 0; i < 29; i++) Frame(EmergencyOutput.Normal);
        Assert.Equal((116, 108, 15000, -15000), Frame(EmergencyOutput.Normal));
        for (int i = 0; i < 29; i++) Frame(EmergencyOutput.Normal);
        Assert.Equal((216, 88, 30000, -30000), Frame(EmergencyOutput.Normal));
    }

    [Fact]
    public void Still_CutsBothTracksWithoutConsumingTheUnderlyingSource()
    {
        var source = new byte[NativeMethods.FrameBytes];
        source[0] = 50;
        var still = new ProgramStill(source);
        source[0] = 200;
        short[] pcm = [1000, -1000];
        var fader = new ProgramFader();
        Assert.Equal(50, fader.Render(new(still, false), source, pcm)[0]);
        Assert.Equal(new short[] { 0, 0 }, pcm);
        pcm[0] = 1800;
        Assert.Equal(200, fader.Render(EmergencyOutput.Normal, source, pcm)[0]);
        Assert.Equal(1800, pcm[0]);
    }
}
