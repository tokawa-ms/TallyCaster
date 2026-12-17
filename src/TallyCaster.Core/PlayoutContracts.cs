namespace TallyCaster.Core;

/// <summary>
/// A clip opened and pre-rolled at its in-point (<c>PreparedCue</c> in the design).
/// Ownership moves to the session when a take succeeds.
/// </summary>
public interface IPreparedMedia : IDisposable
{
    MediaAsset Asset { get; }

    TimeSpan RequestedIn { get; }

    /// <summary>Presentation time of the first video frame at or after <see cref="RequestedIn"/>.</summary>
    TimeSpan EffectiveIn { get; }
}

public enum ProgramEventKind
{
    /// <summary>The clip reached its end; the session now sends black and silence.</summary>
    EndOfMedia,

    /// <summary>The clip could not be read; the session now sends black and silence.</summary>
    ReadFailed,

    /// <summary>Transmission failed. The session has stopped writing.</summary>
    Faulted,
}

/// <summary>
/// A change on the program output. <paramref name="Generation"/> is the value returned by the
/// <see cref="IPlayoutSession.TakeAsync"/> that put <paramref name="Asset"/> on program, so a late event
/// about the previous clip can be told apart from one about the clip that was just taken.
/// </summary>
public sealed record ProgramEvent(
    ProgramEventKind Kind,
    long Generation,
    MediaAsset? Asset,
    MediaError MediaError = MediaError.None,
    OutputError OutputError = OutputError.None,
    string? Stage = null);

public enum ProgramTransport
{
    Play,
    Pause,
    Rewind,
    FastForward,
}

/// <summary>One publish connection with one video and one audio encoder (design: 時計・切替).</summary>
public interface IPlayoutSession : IAsyncDisposable
{
    /// <summary>Raised on the media thread. Handlers must return quickly and must not dispose the session.</summary>
    event EventHandler<ProgramEvent>? ProgramEvent;

    ProgramStatus Status { get; }

    /// <summary>Session-wide override, sampled once per program frame, including across takes and holds.</summary>
    EmergencyOutput Emergency { get; set; }

    /// <summary>The last clip position written successfully, offered as a recovery point after a fault.</summary>
    ProgramPosition? LastSentPosition { get; }

    /// <summary>Opens the encoders, publishes and writes the FLV header. Throws <see cref="OutputException"/>.</summary>
    Task ConnectAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Switches video and audio to <paramref name="media"/> at the next frame boundary and completes when
    /// the first packet from it has been written, returning the new program generation (1, 2, …).
    /// The session owns <paramref name="media"/> from this call on, including on failure.
    /// Throws <see cref="MediaException"/> when the clip fails before the switch (the current program
    /// continues) and <see cref="OutputException"/> on a fault.
    /// </summary>
    Task<long> TakeAsync(IPreparedMedia media, CancellationToken cancellationToken);

    /// <summary>Controls only this live generation. False means the request was stale or unavailable;
    /// media/output errors are reported to the caller. A skip moves the source by ten seconds.</summary>
    Task<bool> TransportAsync(long generation, ProgramTransport operation);

    /// <summary>Flushes and closes the connection normally.</summary>
    Task StopAsync();
}

public interface IPlayoutEngine
{
    Task<IPreparedMedia> PrepareAsync(MediaAsset asset, TimeSpan inPoint, CancellationToken cancellationToken);

    /// <summary>Creates an unconnected session. Must not block; the connection is made by ConnectAsync.</summary>
    IPlayoutSession CreateSession(IngestTarget target, OutputQuality quality);
}
