namespace TallyCaster.Media;

/// <summary>
/// Hands the latest monitor frame (640×360 BGRA) from a media thread to the UI. Triple-buffered: the
/// producer never waits for the UI, and a slow UI simply skips frames (design: モニター).
/// One producer and one consumer at a time.
/// </summary>
public sealed class MonitorFrameSlot
{
    public const int Width = 640;
    public const int Height = 360;
    public const int Stride = Width * 4;
    public const int BufferSize = Stride * Height;

    private readonly object _gate = new();
    private byte[] _write = GC.AllocateArray<byte>(BufferSize, pinned: true);
    private byte[] _ready = GC.AllocateArray<byte>(BufferSize, pinned: true);
    private byte[] _read = GC.AllocateArray<byte>(BufferSize, pinned: true);
    private long _readySequence;
    private long _readSequence;

    /// <summary>Increases every time a frame is published.</summary>
    public long Sequence => Interlocked.Read(ref _readySequence);

    /// <summary>The buffer the producer fills next. Pinned, so it can be passed to native code.</summary>
    internal byte[] WriteBuffer => _write;

    internal void Publish()
    {
        lock (_gate)
        {
            (_write, _ready) = (_ready, _write);
            _readySequence++;
        }
    }

    internal void PublishBlack()
    {
        Span<uint> pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(_write.AsSpan());
        pixels.Fill(0xFF000000);
        Publish();
    }

    /// <summary>
    /// Copies the latest frame into <paramref name="destination"/> when it is newer than
    /// <paramref name="lastSequence"/>, which is then updated. Rows are <see cref="Stride"/> bytes apart
    /// in the source and <paramref name="destinationStride"/> bytes apart in the destination.
    /// </summary>
    public unsafe bool TryCopyLatest(ref long lastSequence, nint destination, int destinationStride)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destinationStride, Stride);
        lock (_gate)
        {
            if (_readySequence == lastSequence || _readySequence == 0)
            {
                return false;
            }

            if (_readSequence != _readySequence)
            {
                (_read, _ready) = (_ready, _read);
                _readSequence = _readySequence;
            }

            lastSequence = _readSequence;
        }

        // Only the consumer touches _read, so the copy needs no lock.
        fixed (byte* source = _read)
        {
            for (int y = 0; y < Height; y++)
            {
                Buffer.MemoryCopy(source + (y * Stride), (byte*)destination + ((long)y * destinationStride), Stride, Stride);
            }
        }

        return true;
    }
}
