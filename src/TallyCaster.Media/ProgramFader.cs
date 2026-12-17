using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>Final output stage. The decoder's picture may be reused while paused, so never modify it.</summary>
internal sealed class ProgramFader
{
    private const int Steps = 2 * NativeMethods.FramesPerSecond;
    private const int Luma = ProgramStill.Width * ProgramStill.Height;
    private readonly byte[] _picture = new byte[NativeMethods.FrameBytes];
    private int _step = Steps;

    public bool Muted { get; private set; }

    public ReadOnlySpan<byte> Render(EmergencyOutput output, byte[] source, Span<short> pcm)
    {
        int previous = _step;
        _step = output.FadeToBlack ? Math.Max(0, _step - 1) : Math.Min(Steps, _step + 1);
        Muted = output.Still is not null || (_step == 0 && previous == 0);
        if (Muted)
            pcm.Clear();
        else if (_step != Steps || previous != Steps)
            FadeAudio(pcm, previous, _step);

        if (output.Still is { } still) return still.Pixels.Span;
        if (_step == Steps) return source;
        if (_step == 0)
        {
            FillBlack(_picture);
        }
        else
        {
            int gain = (_step * 256 + Steps / 2) / Steps;
            FadePlane(source.AsSpan(0, Luma), _picture.AsSpan(0, Luma), 16, gain);
            FadePlane(source.AsSpan(Luma), _picture.AsSpan(Luma), 128, gain);
        }
        return _picture;
    }

    internal static void FillBlack(Span<byte> frame)
    {
        frame[..Luma].Fill(16);
        frame[Luma..].Fill(128);
    }

    private static void FadePlane(ReadOnlySpan<byte> source, Span<byte> dest, int black, int gain)
    {
        for (int i = 0; i < source.Length; i++)
            dest[i] = (byte)(black + (((source[i] - black) * gain + 128) >> 8));
    }

    private static void FadeAudio(Span<short> pcm, int start, int end)
    {
        // Interpolate across this frame's stereo pairs, not in audible 1/30-second volume steps.
        const int Samples = NativeMethods.SamplesPerFrame;
        int numerator = start * Samples;
        for (int i = 0; i < pcm.Length; i += 2)
        {
            numerator += end - start;
            pcm[i] = (short)((long)pcm[i] * numerator / (Steps * Samples));
            pcm[i + 1] = (short)((long)pcm[i + 1] * numerator / (Steps * Samples));
        }
    }
}
