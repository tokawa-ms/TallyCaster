namespace TallyCaster.Core;

/// <summary>A preloaded, immutable limited-range BT.709 NV12 picture at program resolution.</summary>
public sealed class ProgramStill
{
    public const int Width = 1280;
    public const int Height = 720;

    public ProgramStill(ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length != Width * Height * 3 / 2)
            throw new ArgumentException("Expected one program-sized NV12 frame.", nameof(pixels));
        Pixels = pixels.ToArray();
    }

    public ReadOnlyMemory<byte> Pixels { get; }
}

/// <summary>The still covers both the picture and sound, independently of the underlying program fade.</summary>
public sealed record EmergencyOutput(ProgramStill? Still, bool FadeToBlack)
{
    public static EmergencyOutput Normal { get; } = new(null, false);
}
