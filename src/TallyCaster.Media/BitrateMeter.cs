namespace TallyCaster.Media;

/// <summary>
/// Measures the video bitrate over the last 10 seconds of program time from the bytes of the video
/// packets muxed for each program frame (REQ-009). Not thread-safe; the media thread owns it.
/// </summary>
internal sealed class BitrateMeter
{
    /// <summary>A measured value above target × this ratio shows a warning.</summary>
    public const double WarningRatio = 1.15;

    private readonly long[] _bytes;
    private readonly double _windowSeconds;
    private long _frames;
    private long _sum;

    public BitrateMeter(int framesPerSecond = 30, int windowSeconds = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);
        _bytes = new long[framesPerSecond * windowSeconds];
        _windowSeconds = windowSeconds;
    }

    /// <summary>Records the video bytes muxed during one program frame.</summary>
    public void AddFrame(long videoBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(videoBytes);
        int slot = (int)(_frames % _bytes.Length);
        _sum += videoBytes - _bytes[slot];
        _bytes[slot] = videoBytes;
        _frames++;
    }

    /// <summary>The measured video bitrate in kbps, or null while the first window is still filling.</summary>
    public int? Kbps => _frames < _bytes.Length ? null : (int)Math.Round(_sum * 8 / _windowSeconds / 1000);

    public static bool IsAboveTarget(int? measuredKbps, int targetKbps) =>
        measuredKbps is { } measured && measured > targetKbps * WarningRatio;
}
