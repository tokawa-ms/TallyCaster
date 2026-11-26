using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>What the cue preview shows (REQ-004). <see cref="PreviewPlayer.Position"/> is read separately.</summary>
public sealed record PreviewState(MediaAsset? Asset, bool IsPlaying, bool IsAtEnd, MediaError Error)
{
    public static PreviewState Empty { get; } = new(null, false, false, MediaError.None);
}

/// <summary>
/// Plays a clip for the cue preview on its own thread with its own video-only reader, so cueing and seeking
/// never touch the program output. Seeks are coalesced: only the latest request is decoded.
/// </summary>
public sealed class PreviewPlayer : IDisposable
{
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private MediaAsset? _openAsset;
    private long _openVersion;
    private TimeSpan _openAt;
    private TimeSpan? _seek;
    private bool _play;
    private bool _disposed;
    private long _positionTicks;
    private volatile PreviewState _state = PreviewState.Empty;

    /// <summary>Frames shown in the preview, 640×360 BGRA.</summary>
    public MonitorFrameSlot Frames { get; } = new();

    public PreviewState State => _state;

    /// <summary>Presentation time of the frame on screen. Used for "この位置を開始点にする".</summary>
    public TimeSpan Position => TimeSpan.FromTicks(Interlocked.Read(ref _positionTicks));

    /// <summary>Raised on the preview thread when <see cref="State"/> changes (not on every frame).</summary>
    public event EventHandler? StateChanged;

    public void Open(MediaAsset asset, TimeSpan position)
    {
        ArgumentNullException.ThrowIfNull(asset);
        Request(() =>
        {
            _openAsset = asset;
            _openAt = position;
            _openVersion++;
            _seek = null;
            _play = false;
        });
    }

    public void Close() => Request(() =>
    {
        _openAsset = null;
        _openVersion++;
        _seek = null;
        _play = false;
    });

    public void Seek(TimeSpan position) => Request(() => _seek = position < TimeSpan.Zero ? TimeSpan.Zero : position);

    public void Play() => Request(() =>
    {
        if (_state.IsAtEnd && _seek is null)
        {
            _seek = TimeSpan.Zero;
        }

        _play = true;
    });

    public void Pause() => Request(() => _play = false);

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _thread;
            _wake.Set();
        }

        thread?.Join();
        _wake.Dispose();
    }

    private void Request(Action change)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            change();
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "TallyCaster preview" };
                _thread.Start();
            }

            _wake.Set();
        }
    }

    private void Run()
    {
        using PacingTimer timer = new();
        byte[] frame = new byte[NativeMethods.FrameBytes];
        MonitorScaler? scaler = null;
        ClipReader? reader = null;
        long version = 0;
        MediaAsset? asset = null;
        bool atEnd = false;
        MediaError error = MediaError.None;
        bool playing = false;
        long clockStart = 0;
        long frames = 0;
        TimeSpan playBase = TimeSpan.Zero;
        try
        {
            while (true)
            {
                MediaAsset? openAsset;
                long openVersion;
                TimeSpan openAt;
                TimeSpan? seek;
                bool play;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    openAsset = _openAsset;
                    openVersion = _openVersion;
                    openAt = _openAt;
                    seek = _seek;
                    _seek = null;
                    play = _play;
                }

                bool changed = false;
                if (openVersion != version)
                {
                    version = openVersion;
                    reader?.Dispose();
                    reader = null;
                    asset = openAsset;
                    atEnd = false;
                    error = MediaError.None;
                    playing = false;
                    SetPosition(openAt);
                    changed = true;
                    if (asset is null)
                    {
                        Frames.PublishBlack();
                    }
                    else
                    {
                        try
                        {
                            scaler ??= new MonitorScaler();
                            reader = OpenReader(asset);
                            seek = openAt;
                        }
                        catch (MediaException ex)
                        {
                            error = ex.Error;
                            Frames.PublishBlack();
                        }
                    }
                }

                if (reader is not null && seek is { } target)
                {
                    changed = true;
                    playing = false;
                    try
                    {
                        TimeSpan effective = reader.Seek(target);
                        int status = reader.Pull(effective, frame, null, out TimeSpan shown, out int native);
                        if (status != (int)NativeStatus.Ok)
                        {
                            throw NativeErrors.MediaFailure(status, native);
                        }

                        scaler!.Render(frame, Frames);
                        SetPosition(shown);
                        atEnd = false;
                        error = MediaError.None;
                    }
                    catch (MediaException ex)
                    {
                        error = ex.Error;
                    }
                }

                if (play && reader is not null && !atEnd && error == MediaError.None)
                {
                    if (!playing)
                    {
                        playing = true;
                        changed = true;
                        clockStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        frames = 0;
                        playBase = Position;
                    }

                    if (changed)
                    {
                        Publish(asset, playing, atEnd, error);
                    }

                    frames++;
                    timer.WaitUntil(clockStart + (long)((Int128)frames * System.Diagnostics.Stopwatch.Frequency / NativeMethods.FramesPerSecond));
                    int status = reader.Pull(playBase + PlayoutSession.FrameOffset(frames), frame, null, out TimeSpan shown, out int native);
                    if (status == (int)NativeStatus.Ok)
                    {
                        scaler!.Render(frame, Frames);
                        SetPosition(shown);
                        continue;
                    }

                    playing = false;
                    if (status == (int)NativeStatus.Eof)
                    {
                        atEnd = true;
                    }
                    else
                    {
                        error = NativeErrors.ToMediaError(status);
                    }

                    lock (_gate)
                    {
                        _play = false;
                    }

                    Publish(asset, playing, atEnd, error);
                    continue;
                }

                if (playing)
                {
                    playing = false;
                    changed = true;
                }

                if (changed)
                {
                    Publish(asset, playing, atEnd, error);
                }

                _wake.WaitOne();
            }
        }
        catch (OutputException)
        {
            Publish(asset, false, atEnd, MediaError.Unknown);
        }
        finally
        {
            reader?.Dispose();
            scaler?.Dispose();
        }
    }

    private static ClipReader OpenReader(MediaAsset asset)
    {
        MediaEngine.VerifyUnchanged(asset);
        int started = MediaEngine.EnsureMediaFoundation(out int native);
        if (started != (int)NativeStatus.Ok)
        {
            throw new MediaException(MediaError.MediaFoundationUnavailable, native);
        }

        return ClipReader.Open(asset, withAudio: false);
    }

    private void SetPosition(TimeSpan position) => Interlocked.Exchange(ref _positionTicks, position.Ticks);

    private void Publish(MediaAsset? asset, bool playing, bool atEnd, MediaError error)
    {
        PreviewState next = new(asset, playing, atEnd, error);
        if (next == _state)
        {
            return;
        }

        _state = next;
        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Preview StateChanged handler failed: {0}", ex.GetType().Name);
        }
    }
}
