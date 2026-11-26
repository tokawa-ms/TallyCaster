using TallyCaster.Core;

namespace TallyCaster.Media;

/// <summary>
/// A clip opened by its own Source Reader and pre-rolled at the in-point. The playout session takes the
/// reader over when the clip goes on program.
/// </summary>
internal sealed class PreparedMedia(ClipReader reader, TimeSpan requestedIn, TimeSpan effectiveIn) : IPreparedMedia
{
    private ClipReader? _reader = reader;

    public MediaAsset Asset { get; } = reader.Asset;

    public TimeSpan RequestedIn { get; } = requestedIn;

    public TimeSpan EffectiveIn { get; } = effectiveIn;

    /// <summary>Moves the reader to the caller, who then disposes it.</summary>
    public ClipReader TakeReader() =>
        Interlocked.Exchange(ref _reader, null) ?? throw new ObjectDisposedException(nameof(PreparedMedia));

    public void Dispose() => Interlocked.Exchange(ref _reader, null)?.Dispose();
}
