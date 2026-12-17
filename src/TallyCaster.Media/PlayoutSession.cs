using System.Diagnostics;
using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>
/// One publish connection (design: 時計・切替). A dedicated thread owns the program clock: frame n is due at
/// start + n/30 s and is always sent, so video and audio timestamps never jump. A take replaces the source
/// at the next frame boundary; until the first take the clock does not run.
/// </summary>
internal sealed partial class PlayoutSession : IPlayoutSession
{
    private const double FloorDbfs = -90;
    private const double LevelDecayPerFrame = 20.0 / NativeMethods.FramesPerSecond;
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    private readonly Func<PublisherOptions> _options;
    private readonly OutputQuality _quality;
    private readonly MonitorFrameSlot _monitor;
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Guarded by _gate.
    private Publisher? _publisher;
    private MonitorScaler? _scaler;
    private Thread? _thread;
    private Task? _connectTask;
    private bool _connectStarted;
    private PendingTake? _pending;
    private OutputException? _fault;
    private bool _stopRequested;
    private bool _disposed;

    private volatile ProgramStatus _status;
    private volatile ProgramPosition? _lastSent;
    private volatile OutputException? _closeError;
    private volatile EmergencyOutput _emergency = EmergencyOutput.Normal;

    // Media thread only.
    private byte[] _frame = new byte[NativeMethods.FrameBytes];
    private short[] _pcm = new short[NativeMethods.SamplesPerFrame * NativeMethods.Channels];
    private readonly BitrateMeter _meter = new(NativeMethods.FramesPerSecond);
    private readonly ProgramFader _fader = new();
    private ClipReader? _reader;
    private MediaAsset? _asset;
    private PendingTake? _inFlight;
    private long _generation;
    private long _clipStartFrame;
    private TimeSpan _clipStart;
    private TimeSpan _position;
    private bool _holding;
    private bool _paused;
    private bool _forceKeyframe;
    private double? _level;

    public PlayoutSession(Func<PublisherOptions> options, OutputQuality quality, MonitorFrameSlot monitor)
    {
        _options = options;
        _quality = quality;
        _monitor = monitor;
        _status = new ProgramStatus(null, TimeSpan.Zero, false, null, quality, null, false);
    }

    public event EventHandler<ProgramEvent>? ProgramEvent;

    public ProgramStatus Status => _status;

    public EmergencyOutput Emergency { get => _emergency; set => _emergency = value; }

    public ProgramPosition? LastSentPosition => _lastSent;

    /// <summary>Offset of program frame <paramref name="frames"/> from the clock start.</summary>
    public static TimeSpan FrameOffset(long frames) =>
        TimeSpan.FromTicks((long)((Int128)frames * TimeSpan.TicksPerSecond / NativeMethods.FramesPerSecond));

    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connectStarted)
            {
                throw new InvalidOperationException("The session is already connected.");
            }

            _connectStarted = true;
            _connectTask = Task.Run(() => Connect(cancellationToken), cancellationToken);
            return _connectTask;
        }
    }

    public Task<long> TakeAsync(IPreparedMedia media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media is not PreparedMedia prepared)
        {
            media.Dispose();
            throw new ArgumentException("The media was not prepared by this engine.", nameof(media));
        }

        PendingTake take = new(prepared);
        PendingTake? superseded;
        lock (_gate)
        {
            if (_fault is not null || _disposed || _stopRequested || _thread is null)
            {
                Exception error = _fault ?? (Exception)new InvalidOperationException("The session is not sending.");
                prepared.Dispose();
                return Task.FromException<long>(error);
            }

            superseded = _pending;
            _pending = take;
            CancelPendingTransport();
            _wake.Set();
        }

        superseded?.Cancel(CancellationToken.None);
        if (cancellationToken.CanBeCanceled)
        {
            take.Registration = cancellationToken.Register(() => CancelPending(take, cancellationToken));
        }

        return take.Completion.Task;
    }

    public async Task StopAsync()
    {
        Thread? thread;
        Publisher? publisher;
        lock (_gate)
        {
            if (_disposed || _stopRequested)
            {
                return;
            }

            _stopRequested = true;
            CancelPendingTransport();
            thread = _thread;
            publisher = _publisher;
            _wake.Set();
        }

        if (thread is null)
        {
            // Not sending yet (connecting or never connected): there is nothing to flush.
            publisher?.Cancel();
            return;
        }

        await _exited.Task.ConfigureAwait(false);
        if (_closeError is { } error)
        {
            throw error;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Thread? thread;
        Publisher? publisher;
        Task? connect;
        Task seekCleanup;
        bool flushing;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            flushing = _stopRequested && _thread is not null;
            _disposed = true;
            CancelPendingTransport();
            thread = _thread;
            publisher = _publisher;
            connect = _connectTask;
            seekCleanup = _seekCleanup;
            _wake.Set();
        }

        if (flushing)
        {
            await Task.WhenAny(_exited.Task, Task.Delay(StopGrace)).ConfigureAwait(false);
        }

        publisher?.Cancel();
        if (connect is not null)
        {
            try
            {
                await connect.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OutputException or OperationCanceledException)
            {
            }
        }

        if (thread is not null)
        {
            await _exited.Task.ConfigureAwait(false);
        }

        await seekCleanup.ConfigureAwait(false);
        lock (_gate)
        {
            _scaler?.Dispose();
            _publisher?.Dispose();
            _scaler = null;
            _publisher = null;
        }

        _wake.Dispose();
    }

    private void Connect(CancellationToken cancellationToken)
    {
        Publisher publisher = Publisher.Create(_options(), _quality);
        lock (_gate)
        {
            if (_disposed || _stopRequested)
            {
                publisher.Dispose();
                throw new OperationCanceledException(cancellationToken);
            }

            _publisher = publisher;
        }

        try
        {
            publisher.Connect(cancellationToken);
        }
        catch (OutputException) when (IsClosing())
        {
            throw new OperationCanceledException(cancellationToken);
        }

        MonitorScaler scaler = new();
        lock (_gate)
        {
            _scaler = scaler;
            if (_disposed || _stopRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "TallyCaster program",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }
    }

    private bool IsClosing()
    {
        lock (_gate)
        {
            return _disposed || _stopRequested;
        }
    }

    private void CancelPending(PendingTake take, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_pending != take)
            {
                return;
            }

            _pending = null;
        }

        take.Cancel(cancellationToken);
    }

    private PendingTake? Dequeue()
    {
        lock (_gate)
        {
            PendingTake? take = _pending;
            _pending = null;
            return take;
        }
    }

    private void Run()
    {
        bool flush = false;
        try
        {
            using PacingTimer timer = new();
            bool started = false;
            long clockStart = 0;
            long n = 0;
            while (true)
            {
                lock (_gate)
                {
                    if (_disposed || _stopRequested)
                    {
                        flush = !_disposed;
                        break;
                    }
                }

                if (!started)
                {
                    PendingTake? first = Dequeue();
                    if (first is null)
                    {
                        _wake.WaitOne();
                        continue;
                    }

                    if (!Switch(first, 0))
                    {
                        continue;
                    }

                    started = true;
                    clockStart = Stopwatch.GetTimestamp();
                }
                else
                {
                    timer.WaitUntil(clockStart + (long)((Int128)n * Stopwatch.Frequency / NativeMethods.FramesPerSecond));
                    PendingTake? take = Dequeue();
                    if ((take is null || !Switch(take, n)) && !ApplyTransport(n))
                    {
                        Produce(n);
                    }
                }

                if (!Send(n))
                {
                    return;
                }

                n++;
            }
        }
        catch (Exception ex) when (ex is not OutputException)
        {
            Trace.TraceError("Program thread failed: {0}", ex.GetType().Name);
            Fail(new OutputException(OutputError.Unknown, "write"));
        }
        catch (OutputException ex)
        {
            Fail(ex);
        }
        finally
        {
            Finish(flush);
        }
    }

    /// <summary>Puts the taken clip on program. On failure the take fails and the current source stays.</summary>
    private bool Switch(PendingTake take, long n)
    {
        ClipReader next = take.Media.TakeReader();
        TimeSpan at = take.Media.EffectiveIn;
        take.Media.Dispose();
        // Do not let a failed first pull overwrite the frozen program picture.
        byte[] frame = _paused ? new byte[_frame.Length] : _frame;
        int status = next.Pull(at, frame, _pcm, out _, out int native);
        if (status != (int)NativeStatus.Ok)
        {
            next.Dispose();
            take.Fail(NativeErrors.MediaFailure(status, native));
            return false;
        }

        _reader?.Dispose();
        _frame = frame;
        _reader = next;
        _asset = next.Asset;
        _clipStartFrame = n;
        _clipStart = at;
        _position = at;
        _holding = false;
        _paused = false;
        _generation++;
        _forceKeyframe = true;
        _inFlight = take;
        return true;
    }

    private void Produce(long n)
    {
        if (_paused)
        {
            Array.Clear(_pcm);
            return;
        }

        if (_reader is not null && !_holding)
        {
            TimeSpan position = _clipStart + FrameOffset(n - _clipStartFrame);
            int status = _reader.Pull(position, _frame, _pcm, out _, out int native);
            if (status == (int)NativeStatus.Ok)
            {
                _position = position;
                return;
            }

            _holding = true;
            lock (_gate)
            {
                CancelPendingTransport();
            }
            _reader.Dispose();
            _reader = null;
            ProgramEvent e = status == (int)NativeStatus.Eof
                ? new ProgramEvent(ProgramEventKind.EndOfMedia, _generation, _asset)
                : new ProgramEvent(ProgramEventKind.ReadFailed, _generation, _asset, NativeErrors.ToMediaError(status));
            Raise(e);
        }

        FillBlack();
    }

    private bool Send(long n)
    {
        bool keyframe = _forceKeyframe;
        _forceKeyframe = false;
        ReadOnlySpan<byte> picture = _fader.Render(_emergency, _frame, _pcm);
        _scaler!.Render(picture, _monitor);
        int status = _publisher!.Write(picture, _pcm, n, keyframe, out NativeWriteStats stats, out NativeError error);
        if (status != (int)NativeStatus.Ok)
        {
            Fail(NativeErrors.OutputFailure(error));
            return false;
        }

        _meter.AddFrame(stats.VideoBytes);
        UpdateLevel();
        if (_asset is not null && !_holding)
        {
            _lastSent = new ProgramPosition(_asset, _position);
        }

        int? kbps = _meter.Kbps;
        _status = new ProgramStatus(
            _asset, _position, _holding, _level, _quality, kbps, BitrateMeter.IsAboveTarget(kbps, _quality.VideoKbps))
        { IsPaused = _paused, Generation = _generation };

        _applyingTransport?.Completion.TrySetResult(true);
        _applyingTransport = null;

        if (_inFlight is { } done)
        {
            _inFlight = null;
            done.Complete(_generation);
        }

        return true;
    }

    private void Fail(OutputException fault)
    {
        PendingTake? pending;
        bool quiet;
        lock (_gate)
        {
            _fault ??= fault;
            CancelPendingTransport(fault);
            pending = _pending;
            _pending = null;
            quiet = _disposed;
        }

        pending?.Media.Dispose();
        pending?.Fail(fault);
        _inFlight?.Fail(fault);
        _applyingTransport?.Completion.TrySetException(fault);
        _applyingTransport = null;
        _inFlight = null;
        if (!quiet)
        {
            Raise(new ProgramEvent(ProgramEventKind.Faulted, _generation, _asset, OutputError: fault.Error, Stage: fault.Stage));
        }
    }

    private void Finish(bool flush)
    {
        PendingTake? pending;
        Publisher? publisher;
        bool faulted;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
            publisher = _publisher;
            faulted = _fault is not null;
            CancelPendingTransport();
        }

        pending?.Cancel(CancellationToken.None);
        _inFlight?.Cancel(CancellationToken.None);
        _applyingTransport?.Completion.TrySetResult(false);
        _inFlight = null;
        _reader?.Dispose();
        _reader = null;
        if (flush && !faulted && publisher is not null &&
            publisher.Close(flush: true, out NativeError error) != (int)NativeStatus.Ok)
        {
            _closeError = NativeErrors.OutputFailure(error);
        }

        _monitor.PublishBlack();
        _exited.TrySetResult();
    }

    private void FillBlack()
    {
        ProgramFader.FillBlack(_frame);
        Array.Clear(_pcm);
    }

    private void UpdateLevel()
    {
        if (_holding || _asset?.Audio is null)
        {
            _level = null;
            return;
        }

        int peak = 0;
        foreach (short sample in _pcm)
        {
            int magnitude = Math.Abs((int)sample);
            if (magnitude > peak)
            {
                peak = magnitude;
            }
        }

        double dbfs = peak == 0 ? FloorDbfs : Math.Max(FloorDbfs, 20 * Math.Log10(peak / 32768.0));
        _level = !_paused && !_fader.Muted && _level is double previous && previous - LevelDecayPerFrame > dbfs ? previous - LevelDecayPerFrame : dbfs;
    }

    private void Raise(ProgramEvent e)
    {
        try
        {
            ProgramEvent?.Invoke(this, e);
        }
        catch (Exception ex)
        {
            // The media thread must keep its clock even if a handler misbehaves.
            Trace.TraceError("ProgramEvent handler failed: {0}", ex.GetType().Name);
        }
    }

    private sealed class PendingTake(PreparedMedia media)
    {
        public PreparedMedia Media { get; } = media;

        public TaskCompletionSource<long> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenRegistration Registration { get; set; }

        public void Complete(long generation)
        {
            Registration.Unregister();
            Completion.TrySetResult(generation);
        }

        public void Fail(Exception error)
        {
            Registration.Unregister();
            Completion.TrySetException(error);
        }

        public void Cancel(CancellationToken cancellationToken)
        {
            Media.Dispose();
            Registration.Unregister();
            Completion.TrySetCanceled(cancellationToken);
        }
    }
}
