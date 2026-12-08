namespace TallyCaster.Core;

public readonly record struct VideoTrackInfo(int Width, int Height, double FrameRate, string Codec, string Profile);

public readonly record struct AudioTrackInfo(int SampleRate, int Channels, string Codec);

public readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>
/// Offsets that map Source Reader timestamps to clip time (see "時刻の補正" in the design).
/// Clip time = reader time − stream offset − <see cref="FirstVideoTime"/>.
/// </summary>
public readonly record struct StreamTiming(TimeSpan VideoOffset, TimeSpan AudioOffset, TimeSpan FirstVideoTime);

/// <summary>A registered local clip. The file is referenced, never copied.</summary>
public sealed record MediaAsset(
    Guid Id,
    string Path,
    TimeSpan Duration,
    VideoTrackInfo Video,
    AudioTrackInfo? Audio,
    FileStamp Stamp,
    StreamTiming Timing)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string DisplayName => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>The last clip position that was handed to the network successfully.</summary>
public sealed record ProgramPosition(MediaAsset Asset, TimeSpan Position);

/// <summary>Snapshot of what the program output is sending, for the program monitor (REQ-006).</summary>
public sealed record ProgramStatus(
    MediaAsset? Asset,
    TimeSpan Position,
    bool IsHolding,
    double? AudioLevelDbfs,
    OutputQuality Quality,
    int? MeasuredVideoKbps,
    bool MeasuredAboveTarget)
{
    public bool IsPaused { get; init; }

    public long Generation { get; init; }

    public TimeSpan Remaining => Asset is null ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, (Asset.Duration - Position).Ticks));
}
