using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

internal sealed partial class PlayoutSession
{
    private PendingTransport? _transport; // Guarded by _gate.
    private Task _seekCleanup = Task.CompletedTask; // Includes cancelled workers still closing their readers.
    private PendingTransport? _applyingTransport; // Media thread only, until the frame is sent.

    public Task<bool> TransportAsync(long generation, ProgramTransport operation)
    {
        if (!Enum.IsDefined(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        lock (_gate)
        {
            ProgramStatus status = _status;
            if (_disposed || _stopRequested || _fault is not null || _transport is not null || _pending is not null ||
                status.Asset is not { } asset || status.IsHolding || status.Generation != generation)
            {
                return Task.FromResult(false);
            }

            PendingTransport request = new(generation, operation);
            _transport = request;
            if (operation is ProgramTransport.Rewind or ProgramTransport.FastForward)
            {
                // Never reposition the active reader. Preparation may take longer than a frame, or fail.
                TimeSpan target = SkipTarget(status.Position, asset.Duration, operation);
                Task worker = Task.Run(() => PrepareSeek(request, asset, target));
                _seekCleanup = _seekCleanup.IsCompleted ? worker : Task.WhenAll(_seekCleanup, worker);
            }

            return request.Completion.Task;
        }
    }

    internal static TimeSpan SkipTarget(TimeSpan position, TimeSpan duration, ProgramTransport operation)
    {
        long step = 10 * TimeSpan.TicksPerSecond;
        long last = Math.Max(0, duration.Ticks - 1);
        long at = Math.Clamp(position.Ticks, 0, last);
        return TimeSpan.FromTicks(operation == ProgramTransport.Rewind
            ? at - Math.Min(at, step)
            : at + Math.Min(last - at, step));
    }

    private void PrepareSeek(PendingTransport request, MediaAsset asset, TimeSpan target)
    {
        ClipReader? reader = null;
        try
        {
            request.Token.ThrowIfCancellationRequested();
            MediaEngine.VerifyUnchanged(asset);
            reader = ClipReader.Open(asset, withAudio: true);
            TimeSpan at = SeekPlayableFrame(reader, target, request.Token);
            request.Token.ThrowIfCancellationRequested();
            byte[] frame = new byte[NativeMethods.FrameBytes];
            short[] pcm = new short[NativeMethods.SamplesPerFrame * NativeMethods.Channels];
            int status = reader.Pull(at, frame, pcm, out _, out int native);
            if (status != (int)NativeStatus.Ok)
            {
                throw NativeErrors.MediaFailure(status, native);
            }

            lock (_gate)
            {
                if (_transport == request)
                {
                    request.Seek = new SeekFrame(reader, at, frame, pcm);
                    reader = null;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_transport == request)
                {
                    CancelPendingTransport(ex);
                }
            }
        }
        finally
        {
            reader?.Dispose();
        }
    }

    // The container duration can extend beyond the last video frame (e.g. an audio tail).
    // When no frame exists at/after the target, find the last playable frame to program-frame precision.
    private static TimeSpan SeekPlayableFrame(ClipReader reader, TimeSpan target, CancellationToken token)
    {
        long high = target.Ticks;
        long step = FrameOffset(1).Ticks;
        long probe = high;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                TimeSpan effective = reader.Seek(TimeSpan.FromTicks(probe));
                long low = Math.Max(probe, effective.Ticks);
                if (high - low <= FrameOffset(1).Ticks)
                {
                    return effective;
                }

                // A long tail required backing up more than one frame. Refine the last successful seek.
                while (high - low > FrameOffset(1).Ticks)
                {
                    token.ThrowIfCancellationRequested();
                    long mid = low + ((high - low) / 2);
                    try
                    {
                        effective = reader.Seek(TimeSpan.FromTicks(mid));
                        low = Math.Max(mid, effective.Ticks);
                    }
                    catch (MediaException ex) when (ex.Error == MediaError.NoFrameAfterInPoint)
                    {
                        high = mid;
                    }
                }

                return reader.Seek(effective);
            }
            catch (MediaException ex) when (ex.Error == MediaError.NoFrameAfterInPoint && probe > 0)
            {
                high = probe;
                probe -= Math.Min(probe, step);
                step += Math.Min(step, long.MaxValue - step);
            }
        }
    }

    // Called at a frame boundary. True means _frame and _pcm are already ready for this clock tick.
    private bool ApplyTransport(long n)
    {
        PendingTransport request;
        lock (_gate)
        {
            if (_transport is not { } pending)
            {
                return false;
            }

            if (pending.Generation != _generation || _holding || _reader is null || _pending is not null)
            {
                CancelPendingTransport();
                return false;
            }

            if (pending.Operation is ProgramTransport.Rewind or ProgramTransport.FastForward && pending.Seek is null)
            {
                return false;
            }

            request = pending;
            _transport = null;
            _applyingTransport = request;
        }

        if (request.Seek is { } seek)
        {
            _reader.Dispose();
            _reader = seek.Reader;
            _frame = seek.Frame;
            _pcm = seek.Pcm;
            _position = _clipStart = seek.Position;
            _clipStartFrame = n;
            _forceKeyframe = true;
            if (_paused)
            {
                Array.Clear(_pcm);
            }

            return true;
        }

        if (request.Operation == ProgramTransport.Pause)
        {
            _paused = true;
        }
        else if (_paused)
        {
            _paused = false;
            _clipStart = _position;
            _clipStartFrame = n - 1; // Resume with the next source frame, not the paused interval.
        }

        return false;
    }

    // Called with _gate held. A worker still preparing a seek retains its own reader until it exits.
    private void CancelPendingTransport(Exception? error = null)
    {
        if (_transport is not { } pending)
        {
            return;
        }

        _transport = null;
        pending.Cancel.Cancel();
        if (pending.Seek is { } seek)
        {
            seek.Reader.Dispose();
        }

        if (error is null)
        {
            pending.Completion.TrySetResult(false);
        }
        else
        {
            pending.Completion.TrySetException(error);
        }
    }

    private sealed record SeekFrame(ClipReader Reader, TimeSpan Position, byte[] Frame, short[] Pcm);

    private sealed class PendingTransport(long generation, ProgramTransport operation)
    {
        public long Generation { get; } = generation;
        public ProgramTransport Operation { get; } = operation;
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource Cancel { get; } = new();
        public CancellationToken Token => Cancel.Token;
        public SeekFrame? Seek { get; set; }
    }
}
