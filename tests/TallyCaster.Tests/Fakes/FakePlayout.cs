using TallyCaster.Core;

namespace TallyCaster.Tests.Fakes;

internal static class TestAssets
{
    public static MediaAsset Create(string name, TimeSpan duration) => new(
        Guid.NewGuid(),
        $@"C:\media\{name}.mp4",
        duration,
        new VideoTrackInfo(1920, 1080, 30, "H.264", "High"),
        new AudioTrackInfo(48000, 2, "AAC"),
        new FileStamp(1, DateTime.UnixEpoch),
        default);

    public static IngestTarget Target()
    {
        IngestTarget.TryCreate("rtmps://ingest.example.test/live", "dummy-key", out var target);
        return target!;
    }

    /// <summary>Polls until <paramref name="condition"/> holds, for work the controller schedules on the pool.</summary>
    public static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met within 5 seconds.");
            }

            await Task.Delay(10);
        }
    }
}

internal sealed class FakePrepared(MediaAsset asset, TimeSpan requestedIn, TimeSpan effectiveIn) : IPreparedMedia
{
    public MediaAsset Asset { get; } = asset;

    public TimeSpan RequestedIn { get; } = requestedIn;

    public TimeSpan EffectiveIn { get; } = effectiveIn;

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

internal sealed class PendingPrepare(MediaAsset asset, TimeSpan inPoint, CancellationToken token)
{
    public MediaAsset Asset { get; } = asset;

    public TimeSpan InPoint { get; } = inPoint;

    public CancellationToken Token { get; } = token;

    public TaskCompletionSource<IPreparedMedia> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakePrepared Complete()
    {
        var prepared = new FakePrepared(Asset, InPoint, InPoint + TimeSpan.FromMilliseconds(10));
        Completion.SetResult(prepared);
        return prepared;
    }

    public void Fail(MediaError error) => Completion.SetException(new MediaException(error));
}

internal sealed class FakeEngine : IPlayoutEngine
{
    /// <summary>When true, preparations complete immediately; otherwise they wait in <see cref="Pending"/>.</summary>
    public bool AutoComplete { get; set; } = true;

    public List<PendingPrepare> Pending { get; } = [];

    public List<FakePrepared> Prepared { get; } = [];

    public List<FakeSession> Sessions { get; } = [];

    /// <summary>Configures each new session before the controller uses it.</summary>
    public Action<FakeSession>? OnCreateSession { get; set; }

    public Task<IPreparedMedia> PrepareAsync(MediaAsset asset, TimeSpan inPoint, CancellationToken cancellationToken)
    {
        var pending = new PendingPrepare(asset, inPoint, cancellationToken);
        Pending.Add(pending);
        if (AutoComplete)
        {
            Prepared.Add(pending.Complete());
        }

        return pending.Completion.Task;
    }

    public IPlayoutSession CreateSession(IngestTarget target, OutputQuality quality)
    {
        var session = new FakeSession(quality);
        OnCreateSession?.Invoke(session);
        Sessions.Add(session);
        return session;
    }
}

internal sealed class FakeSession(OutputQuality quality) : IPlayoutSession
{
    private long _generation;

    public event EventHandler<ProgramEvent>? ProgramEvent;

    public OutputQuality Quality { get; } = quality;

    public ProgramStatus Status { get; private set; } = new(null, TimeSpan.Zero, false, null, quality, null, false);

    public EmergencyOutput Emergency { get; set; } = EmergencyOutput.Normal;

    public Exception? TransportFailure { get; set; }

    public List<ProgramTransport> TransportCalls { get; } = [];

    public ProgramPosition? LastSentPosition { get; set; }

    /// <summary>When set, ConnectAsync waits for this task (and honours cancellation).</summary>
    public TaskCompletionSource? ConnectGate { get; set; }

    public Exception? ConnectFailure { get; set; }

    /// <summary>When set, TakeAsync waits for this task before switching.</summary>
    public TaskCompletionSource? TakeGate { get; set; }

    public Exception? TakeFailure { get; set; }

    public int ConnectCalls { get; private set; }

    public int StopCalls { get; private set; }

    public bool IsDisposed { get; private set; }

    public List<IPreparedMedia> Taken { get; } = [];

    public long Generation => _generation;

    public void SetPosition(TimeSpan position) => Status = Status with { Position = position };
    public void SetStatusGeneration(long generation) => Status = Status with { Generation = generation };

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        ConnectCalls++;
        if (ConnectGate is not null)
        {
            await ConnectGate.Task.WaitAsync(cancellationToken);
        }

        if (ConnectFailure is not null)
        {
            throw ConnectFailure;
        }
    }

    public async Task<long> TakeAsync(IPreparedMedia media, CancellationToken cancellationToken)
    {
        Taken.Add(media);
        if (TakeGate is not null)
        {
            await TakeGate.Task.WaitAsync(cancellationToken);
        }

        if (TakeFailure is not null)
        {
            media.Dispose();
            throw TakeFailure;
        }

        Status = new ProgramStatus(media.Asset, media.EffectiveIn, false, null, Quality, null, false) { Generation = ++_generation };
        return _generation;
    }

    public Task<bool> TransportAsync(long generation, ProgramTransport operation)
    {
        if (generation != _generation)
        {
            return Task.FromResult(false);
        }

        TransportCalls.Add(operation);
        if (TransportFailure is { } error)
        {
            return Task.FromException<bool>(error);
        }

        if (operation is ProgramTransport.Play or ProgramTransport.Pause)
        {
            Status = Status with { IsPaused = operation == ProgramTransport.Pause };
        }

        return Task.FromResult(true);
    }

    public Task StopAsync()
    {
        StopCalls++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        return ValueTask.CompletedTask;
    }

    public void Raise(ProgramEventKind kind, long? generation = null, OutputError outputError = OutputError.None) =>
        ProgramEvent?.Invoke(this, new ProgramEvent(kind, generation ?? _generation, null, MediaError.None, outputError, "write"));
}
