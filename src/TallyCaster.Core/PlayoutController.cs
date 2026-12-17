namespace TallyCaster.Core;

/// <summary>State of the program output (REQ-007).</summary>
public enum ProgramState
{
    Idle,
    Connecting,
    Live,
    Holding,
    Stopping,
    Faulted,
}

/// <summary>State of the single cue slot (REQ-003, REQ-004).</summary>
public enum CueState
{
    Empty,
    Preparing,
    Ready,
    Invalid,
}

public enum CueRequestResult
{
    Ready,

    /// <summary>A newer cue request replaced this one before it finished.</summary>
    Superseded,

    Failed,

    /// <summary>A take is in progress; the cue cannot change until it completes.</summary>
    Busy,

    InvalidInPoint,

    NoCue,
}

public enum TakeResult
{
    Taken,
    NotReady,
    Busy,
    NoTarget,
    InvalidState,
    MediaFailed,
    OutputFailed,
    Cancelled,
}

public sealed record CueStatus(
    CueState State,
    long Revision,
    MediaAsset? Asset,
    TimeSpan RequestedIn,
    TimeSpan? EffectiveIn,
    MediaError Error)
{
    public static CueStatus Empty(long revision) => new(CueState.Empty, revision, null, TimeSpan.Zero, null, MediaError.None);
}

/// <summary>Immutable view of the controller for the UI. The program and the cue are independent.</summary>
public sealed record PlayoutSnapshot(
    ProgramState State,
    CueStatus Cue,
    bool IsTaking,
    bool HasTarget,
    OutputQuality Quality,
    MediaAsset? ProgramAsset,
    ProgramEvent? HoldReason,
    OutputError Fault,
    string? FaultStage,
    ProgramPosition? RecoveryCandidate)
{
    /// <summary>Tally: lit only while packets from a clip or the hold signal are actually being written.</summary>
    public bool IsOnAir => State is ProgramState.Live or ProgramState.Holding;

    /// <summary>Identifies the successful take across cuts, re-takes of the same file and new sessions.</summary>
    public long ProgramTakeId { get; init; }

    public EmergencyOutput Emergency { get; init; } = EmergencyOutput.Normal;

    public bool CanEditSettings => State is ProgramState.Idle or ProgramState.Faulted;

    public bool CanEditCue => !IsTaking;

    public bool CanStop => State is ProgramState.Connecting or ProgramState.Live or ProgramState.Holding;

    public bool CanTake =>
        !IsTaking
        && Cue.State == CueState.Ready
        && (State is ProgramState.Live or ProgramState.Holding
            || (State is ProgramState.Idle or ProgramState.Faulted && HasTarget));
}

/// <summary>
/// The playout state machine (TASK-004). It owns the cue slot and at most one session, serialises takes,
/// discards stale preparations by revision, and never changes the program from a cue operation.
/// </summary>
public sealed class PlayoutController : IAsyncDisposable
{
    private readonly IPlayoutEngine _engine;
    private readonly object _gate = new();
    private readonly List<ProgramEvent> _eventsDuringTake = [];

    private ProgramState _state = ProgramState.Idle;
    private CueStatus _cue = CueStatus.Empty(0);
    private IPreparedMedia? _prepared;

    // Token sources here have no timer and are cancelled outside _gate, possibly after their operation
    // finished, so they are left to the GC instead of being disposed.
    private CancellationTokenSource? _prepareCts;
    private Task _preparation = Task.CompletedTask;

    private IngestTarget? _target;
    private OutputQuality _quality;

    private IPlayoutSession? _session;
    private long _generation;
    private long _programTakeId;
    private long? _armedTransportId;
    private MediaAsset? _programAsset;
    private ProgramEvent? _holdReason;
    private OutputError _fault;
    private string? _faultStage;
    private ProgramPosition? _recovery;

    private bool _taking;
    private CancellationTokenSource? _takeCts;
    private Task<TakeResult> _take = Task.FromResult(TakeResult.Taken);
    private bool _disposed;

    public PlayoutController(IPlayoutEngine engine, OutputQuality quality)
    {
        _engine = engine;
        _quality = quality.IsValid ? quality : OutputQuality.Default;
    }

    /// <summary>Raised after any state change, on the thread that caused it. Read <see cref="Snapshot"/>.</summary>
    public event EventHandler? Changed;

    public PlayoutSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new PlayoutSnapshot(
                    _state, _cue, _taking, _target is not null, _quality, _programAsset,
                    _holdReason, _fault, _faultStage, _recovery)
                { ProgramTakeId = _programTakeId, Emergency = _session?.Emergency ?? EmergencyOutput.Normal };
            }
        }
    }

    /// <summary>Live status of the current session for the program monitor, or null when not connected.</summary>
    public ProgramStatus? ProgramStatus
    {
        get
        {
            IPlayoutSession? session;
            lock (_gate)
            {
                session = _session;
            }

            return session?.Status;
        }
    }

    public bool TryArmTransport(long expectedTakeId)
    {
        lock (_gate)
        {
            if (!CanControl(expectedTakeId))
            {
                return false;
            }

            _armedTransportId = expectedTakeId;
            return true;
        }
    }

    public bool TrySetEmergency(EmergencyOutput output)
    {
        lock (_gate)
        {
            if (_disposed || _state is not (ProgramState.Live or ProgramState.Holding) || _session is null)
                return false;
            _session.Emergency = output;
        }

        Publish();
        return true;
    }

    public void DisarmTransport(long expectedTakeId)
    {
        lock (_gate)
        {
            if (_armedTransportId == expectedTakeId)
            {
                _armedTransportId = null;
            }
        }
    }

    public Task<bool> TransportAsync(long expectedTakeId, ProgramTransport operation)
    {
        lock (_gate)
        {
            if (_armedTransportId != expectedTakeId || !CanControl(expectedTakeId))
            {
                return Task.FromResult(false);
            }

            return _session!.TransportAsync(_generation, operation);
        }
    }

    private bool CanControl(long takeId) => !_disposed && !_taking && _state == ProgramState.Live && _session is not null && takeId == _programTakeId;

    /// <summary>The preparation started most recently. Lets callers and tests wait for it.</summary>
    internal Task PendingPreparation
    {
        get
        {
            lock (_gate)
            {
                return _preparation;
            }
        }
    }

    /// <summary>
    /// Sets the destination and quality for the next session. Allowed only in Idle and Faulted (REQ-001,
    /// REQ-009); the running session keeps the values it was created with.
    /// </summary>
    public bool TryApplySettings(IngestTarget? target, OutputQuality quality)
    {
        if (!quality.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(quality));
        }

        lock (_gate)
        {
            if (_state is not (ProgramState.Idle or ProgramState.Faulted))
            {
                return false;
            }

            _target = target;
            _quality = quality;
        }

        Publish();
        return true;
    }

    /// <summary>Puts <paramref name="asset"/> in the cue slot at <paramref name="inPoint"/> and prepares it.</summary>
    public Task<CueRequestResult> PrepareAsync(MediaAsset asset, TimeSpan inPoint)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (InPoint.Validate(inPoint, asset.Duration) != InPointError.None)
        {
            return Task.FromResult(CueRequestResult.InvalidInPoint);
        }

        return StartPreparation(asset, inPoint);
    }

    /// <summary>Re-prepares the clip in the cue slot from a new in-point.</summary>
    public Task<CueRequestResult> SetInPointAsync(TimeSpan inPoint)
    {
        MediaAsset? asset;
        lock (_gate)
        {
            asset = _cue.Asset;
        }

        return asset is null ? Task.FromResult(CueRequestResult.NoCue) : PrepareAsync(asset, inPoint);
    }

    public bool ClearCue()
    {
        IPreparedMedia? discarded;
        CancellationTokenSource? preparation;
        lock (_gate)
        {
            if (_taking)
            {
                return false;
            }

            preparation = _prepareCts;
            _prepareCts = null;
            discarded = _prepared;
            _prepared = null;
            _cue = CueStatus.Empty(_cue.Revision + 1);
        }

        preparation?.Cancel();
        discarded?.Dispose();
        Publish();
        return true;
    }

    /// <summary>
    /// First take: connects and starts the program. Later takes: cuts to the cue on the same connection.
    /// A second call while a take is running returns <see cref="TakeResult.Busy"/>.
    /// </summary>
    public Task<TakeResult> TakeAsync() => TakeAsync(null);

    /// <summary>With an expected snapshot, take only the cue revision and program state the operator saw.</summary>
    public Task<TakeResult> TakeAsync(PlayoutSnapshot? expected)
    {
        IPlayoutSession session;
        IPreparedMedia media;
        bool firstTake;
        CancellationToken token;
        TaskCompletionSource<TakeResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_taking)
            {
                return Task.FromResult(TakeResult.Busy);
            }

            if (_cue.State != CueState.Ready || _prepared is null)
            {
                return Task.FromResult(TakeResult.NotReady);
            }

            if (expected is not null && (expected.State != _state || expected.ProgramTakeId != _programTakeId ||
                expected.Cue.Revision != _cue.Revision ||
                !ReferenceEquals(expected.HoldReason, _holdReason)))
            {
                return Task.FromResult(TakeResult.InvalidState);
            }

            switch (_state)
            {
                case ProgramState.Idle or ProgramState.Faulted:
                    if (_target is null)
                    {
                        return Task.FromResult(TakeResult.NoTarget);
                    }

                    session = _engine.CreateSession(_target, _quality);
                    session.ProgramEvent += OnProgramEvent;
                    _session = session;
                    _state = ProgramState.Connecting;
                    _generation = 0;
                    _programAsset = null;
                    _holdReason = null;
                    _fault = OutputError.None;
                    _faultStage = null;
                    _recovery = null;
                    firstTake = true;
                    break;

                case ProgramState.Live or ProgramState.Holding:
                    session = _session!;
                    firstTake = false;
                    break;

                default:
                    return Task.FromResult(TakeResult.InvalidState);
            }

            _taking = true;
            _takeCts = new CancellationTokenSource();
            token = _takeCts.Token;
            media = _prepared;
            _eventsDuringTake.Clear();
            _take = completion.Task;
        }

        Publish();
        _ = RunTakeAsync(session, media, firstTake, token, completion);
        return completion.Task;
    }

    /// <summary>
    /// Normal stop (REQ-007): Stopping → Idle, keeping the cue. While connecting, cancels the connection.
    /// </summary>
    public async Task StopAsync()
    {
        while (true)
        {
            Task pendingTake;
            IPlayoutSession? session;
            CancellationTokenSource? cancelConnect = null;
            lock (_gate)
            {
                if (_taking)
                {
                    if (_state == ProgramState.Connecting)
                    {
                        cancelConnect = _takeCts;
                    }

                    pendingTake = _take;
                    session = null;
                }
                else if (_state is ProgramState.Live or ProgramState.Holding)
                {
                    _state = ProgramState.Stopping;
                    session = _session;
                    pendingTake = Task.CompletedTask;
                }
                else
                {
                    return;
                }
            }

            if (session is null)
            {
                // Cancel outside the lock: cancellation callbacks run synchronously and re-enter the controller.
                cancelConnect?.Cancel();
                await pendingTake.ConfigureAwait(false);
                continue;
            }

            Publish();
            await CloseSessionAsync(session, stop: true).ConfigureAwait(false);
            lock (_gate)
            {
                if (_session == session)
                {
                    _session = null;
                    _state = ProgramState.Idle;
                    _programAsset = null;
                    _holdReason = null;
                }
            }

            Publish();
            return;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        IPreparedMedia? prepared;
        IPlayoutSession? session;
        CancellationTokenSource? preparation;
        lock (_gate)
        {
            _disposed = true;
            preparation = _prepareCts;
            _prepareCts = null;
            prepared = _prepared;
            _prepared = null;
            session = _session;
            _session = null;
        }

        preparation?.Cancel();
        prepared?.Dispose();
        if (session is not null)
        {
            await CloseSessionAsync(session, stop: false).ConfigureAwait(false);
        }
    }

    private Task<CueRequestResult> StartPreparation(MediaAsset asset, TimeSpan inPoint)
    {
        IPreparedMedia? discarded;
        CancellationTokenSource? previous;
        long revision;
        CancellationTokenSource cts = new();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_taking)
            {
                return Task.FromResult(CueRequestResult.Busy);
            }

            previous = _prepareCts;
            _prepareCts = cts;
            discarded = _prepared;
            _prepared = null;
            revision = _cue.Revision + 1;
            _cue = new CueStatus(CueState.Preparing, revision, asset, inPoint, null, MediaError.None);
        }

        // The older preparation sees the new revision and discards its result even if it finishes first.
        previous?.Cancel();
        discarded?.Dispose();
        Publish();
        Task<CueRequestResult> task = RunPreparationAsync(revision, asset, inPoint, cts);
        lock (_gate)
        {
            if (_cue.Revision == revision)
            {
                _preparation = task;
            }
        }

        return task;
    }

    private async Task<CueRequestResult> RunPreparationAsync(
        long revision, MediaAsset asset, TimeSpan inPoint, CancellationTokenSource cts)
    {
        IPreparedMedia? prepared = null;
        MediaError error = MediaError.None;
        try
        {
            prepared = await _engine.PrepareAsync(asset, inPoint, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return CueRequestResult.Superseded;
        }
        catch (MediaException ex)
        {
            error = ex.Error;
        }
        catch (Exception)
        {
            error = MediaError.Unknown;
        }
        finally
        {
            lock (_gate)
            {
                if (_prepareCts == cts)
                {
                    _prepareCts = null;
                }
            }
        }

        bool current;
        lock (_gate)
        {
            current = _cue.Revision == revision && !_disposed;
            if (current && prepared is not null)
            {
                _prepared = prepared;
                _cue = _cue with { State = CueState.Ready, EffectiveIn = prepared.EffectiveIn };
            }
            else if (current)
            {
                _cue = _cue with { State = CueState.Invalid, Error = error };
            }
        }

        if (!current)
        {
            prepared?.Dispose();
            return CueRequestResult.Superseded;
        }

        Publish();
        return prepared is not null ? CueRequestResult.Ready : CueRequestResult.Failed;
    }

    private async Task RunTakeAsync(
        IPlayoutSession session,
        IPreparedMedia media,
        bool firstTake,
        CancellationToken token,
        TaskCompletionSource<TakeResult> completion)
    {
        TakeResult result;
        try
        {
            result = await ExecuteTakeAsync(session, media, firstTake, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
            return;
        }
        finally
        {
            lock (_gate)
            {
                if (_take == completion.Task)
                {
                    _takeCts = null;
                }
            }
        }

        completion.SetResult(result);
    }

    /// <summary>Any failure of the session other than a clip error ends the session as an output fault.</summary>
    private static Exception AsOutputFailure(Exception ex, string stage) =>
        ex is OutputException or OperationCanceledException ? ex : new OutputException(OutputError.Unknown, stage);

    private async Task<TakeResult> ExecuteTakeAsync(
        IPlayoutSession session, IPreparedMedia media, bool firstTake, CancellationToken token)
    {
        if (firstTake)
        {
            try
            {
                await session.ConnectAsync(token).ConfigureAwait(false);
            }
            catch (Exception caught)
            {
                // The cue was not handed over, so it stays Ready for another try.
                Exception ex = AsOutputFailure(caught, "connect");
                lock (_gate)
                {
                    _taking = false;
                    _session = null;
                    _eventsDuringTake.Clear();
                    SetFaultOrIdle(ex);
                }

                await CloseSessionAsync(session, stop: false).ConfigureAwait(false);
                Publish();
                return ex is OutputException ? TakeResult.OutputFailed : TakeResult.Cancelled;
            }
        }

        MediaAsset asset = media.Asset;
        TimeSpan requestedIn = media.RequestedIn;
        lock (_gate)
        {
            _prepared = null;
        }

        try
        {
            long generation = await session.TakeAsync(media, token).ConfigureAwait(false);
            List<ProgramEvent> pending;
            lock (_gate)
            {
                _taking = false;
                _generation = generation;
                _programTakeId++;
                _programAsset = asset;
                _holdReason = null;
                _state = ProgramState.Live;
                _cue = CueStatus.Empty(_cue.Revision + 1);
                pending = DrainEventsDuringTake();
            }

            Publish();
            ReplayEvents(session, pending);
            return TakeResult.Taken;
        }
        catch (MediaException ex)
        {
            List<ProgramEvent> pending;
            lock (_gate)
            {
                _taking = false;
                _cue = _cue with { State = CueState.Invalid, EffectiveIn = null, Error = ex.Error };
                if (firstTake)
                {
                    _state = ProgramState.Stopping;
                }

                pending = DrainEventsDuringTake();
            }

            Publish();
            if (firstTake)
            {
                await CloseSessionAsync(session, stop: true).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_session == session)
                    {
                        _session = null;
                        _state = ProgramState.Idle;
                    }
                }

                Publish();
            }
            else
            {
                ReplayEvents(session, pending);
            }

            return TakeResult.MediaFailed;
        }
        catch (Exception caught)
        {
            // The session consumed the reader. Keep the cue by preparing the same clip and in-point again.
            Exception ex = AsOutputFailure(caught, "take");
            bool reprepare;
            lock (_gate)
            {
                _taking = false;
                _eventsDuringTake.Clear();
                if (_session == session)
                {
                    _recovery = session.LastSentPosition;
                    _session = null;
                    SetFaultOrIdle(ex);
                }

                reprepare = !_disposed;
            }

            await CloseSessionAsync(session, stop: false).ConfigureAwait(false);
            if (reprepare)
            {
                _ = StartPreparation(asset, requestedIn);
            }
            else
            {
                Publish();
            }

            return ex is OutputException ? TakeResult.OutputFailed : TakeResult.Cancelled;
        }
    }

    private void OnProgramEvent(object? sender, ProgramEvent e)
    {
        bool changed = false;
        IPlayoutSession? faulted = null;
        lock (_gate)
        {
            if (sender is not IPlayoutSession session || session != _session)
            {
                return;
            }

            if (_taking)
            {
                _eventsDuringTake.Add(e);
                return;
            }

            changed = ApplyEvent(session, e, ref faulted);
        }

        if (faulted is not null)
        {
            // This handler runs on the media thread; closing the session joins it, so do it elsewhere.
            _ = Task.Run(() => CloseSessionAsync(faulted, stop: false));
        }

        if (changed)
        {
            Publish();
        }
    }

    private void ReplayEvents(IPlayoutSession session, List<ProgramEvent> events)
    {
        bool changed = false;
        IPlayoutSession? faulted = null;
        lock (_gate)
        {
            if (session != _session)
            {
                return;
            }

            foreach (ProgramEvent e in events)
            {
                changed |= ApplyEvent(session, e, ref faulted);
            }
        }

        if (faulted is not null)
        {
            _ = Task.Run(() => CloseSessionAsync(faulted, stop: false));
        }

        if (changed)
        {
            Publish();
        }
    }

    private bool ApplyEvent(IPlayoutSession session, ProgramEvent e, ref IPlayoutSession? faulted)
    {
        switch (e.Kind)
        {
            case ProgramEventKind.EndOfMedia or ProgramEventKind.ReadFailed:
                if (_state != ProgramState.Live || e.Generation != _generation)
                {
                    return false;
                }

                _state = ProgramState.Holding;
                _holdReason = e;
                return true;

            case ProgramEventKind.Faulted:
                if (_state is not (ProgramState.Live or ProgramState.Holding))
                {
                    return false;
                }

                _recovery = session.LastSentPosition;
                _session = null;
                _state = ProgramState.Faulted;
                _fault = e.OutputError == OutputError.None ? OutputError.Unknown : e.OutputError;
                _faultStage = e.Stage;
                faulted = session;
                return true;

            default:
                return false;
        }
    }

    private List<ProgramEvent> DrainEventsDuringTake()
    {
        List<ProgramEvent> pending = [.. _eventsDuringTake];
        _eventsDuringTake.Clear();
        return pending;
    }

    private void SetFaultOrIdle(Exception ex)
    {
        if (ex is OutputException output)
        {
            _state = ProgramState.Faulted;
            _fault = output.Error;
            _faultStage = output.Stage;
        }
        else
        {
            _state = ProgramState.Idle;
        }
    }

    private async Task CloseSessionAsync(IPlayoutSession session, bool stop)
    {
        // Closing must always reach Idle or Faulted; a failed flush or teardown cannot block the state machine.
        session.ProgramEvent -= OnProgramEvent;
        try
        {
            if (stop)
            {
                await session.StopAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }

        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private void Publish() => Changed?.Invoke(this, EventArgs.Empty);
}
