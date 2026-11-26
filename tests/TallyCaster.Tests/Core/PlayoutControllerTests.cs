using TallyCaster.Core;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.Core;

public sealed class PlayoutControllerTests
{
    private static readonly TimeSpan TwoThirtyFive = TimeSpan.FromSeconds(155);

    private readonly FakeEngine _engine = new();
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(5));
    private readonly MediaAsset _b = TestAssets.Create("B", TimeSpan.FromMinutes(5));

    private PlayoutController CreateController(bool withTarget = true)
    {
        var controller = new PlayoutController(_engine, OutputQuality.Default);
        if (withTarget)
        {
            Assert.True(controller.TryApplySettings(TestAssets.Target(), OutputQuality.Default));
        }

        return controller;
    }

    private async Task<PlayoutController> CreateLiveAsync(MediaAsset asset)
    {
        var controller = CreateController();
        Assert.Equal(CueRequestResult.Ready, await controller.PrepareAsync(asset, TimeSpan.Zero));
        Assert.Equal(TakeResult.Taken, await controller.TakeAsync());
        return controller;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(155)]
    public async Task Prepare_AtValidInPoint_MakesCueReady(int seconds)
    {
        var controller = CreateController();

        var result = await controller.PrepareAsync(_a, TimeSpan.FromSeconds(seconds));

        var cue = controller.Snapshot.Cue;
        Assert.Equal(CueRequestResult.Ready, result);
        Assert.Equal(CueState.Ready, cue.State);
        Assert.Equal(TimeSpan.FromSeconds(seconds), cue.RequestedIn);
        Assert.Equal(TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(10), cue.EffectiveIn);
        Assert.True(controller.Snapshot.CanTake);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(300)]
    [InlineData(301)]
    public async Task Prepare_InvalidInPoint_KeepsExistingCue(int seconds)
    {
        var controller = CreateController();
        await controller.PrepareAsync(_a, TwoThirtyFive);
        var before = controller.Snapshot.Cue;

        var result = await controller.PrepareAsync(_b, TimeSpan.FromSeconds(seconds));

        Assert.Equal(CueRequestResult.InvalidInPoint, result);
        Assert.Equal(before, controller.Snapshot.Cue);
        Assert.False(_engine.Prepared[0].IsDisposed);
        Assert.Single(_engine.Pending);
    }

    [Fact]
    public async Task Prepare_LateCompletionOfOlderRequest_IsDiscarded()
    {
        var controller = CreateController();
        _engine.AutoComplete = false;
        var first = controller.PrepareAsync(_a, TimeSpan.Zero);
        var second = controller.PrepareAsync(_b, TwoThirtyFive);
        Assert.True(_engine.Pending[0].Token.IsCancellationRequested);

        var preparedB = _engine.Pending[1].Complete();
        Assert.Equal(CueRequestResult.Ready, await second);
        var lateA = _engine.Pending[0].Complete();

        Assert.Equal(CueRequestResult.Superseded, await first);
        Assert.True(lateA.IsDisposed);
        Assert.False(preparedB.IsDisposed);
        Assert.Equal(_b, controller.Snapshot.Cue.Asset);
        Assert.Equal(CueState.Ready, controller.Snapshot.Cue.State);
    }

    [Fact]
    public async Task Prepare_SameAssetAgainAtAnotherPosition_ReplacesCue()
    {
        var controller = CreateController();
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        var firstRevision = controller.Snapshot.Cue.Revision;

        await controller.PrepareAsync(_a, TwoThirtyFive);

        var cue = controller.Snapshot.Cue;
        Assert.True(_engine.Prepared[0].IsDisposed);
        Assert.Equal(_a, cue.Asset);
        Assert.Equal(TwoThirtyFive, cue.RequestedIn);
        Assert.True(cue.Revision > firstRevision);
    }

    [Fact]
    public async Task Prepare_Failure_MarksCueInvalidWithReason()
    {
        var controller = CreateController();
        _engine.AutoComplete = false;
        var task = controller.PrepareAsync(_a, TwoThirtyFive);
        Assert.False(controller.Snapshot.CanTake);

        _engine.Pending[0].Fail(MediaError.NoFrameAfterInPoint);

        Assert.Equal(CueRequestResult.Failed, await task);
        Assert.Equal(CueState.Invalid, controller.Snapshot.Cue.State);
        Assert.Equal(MediaError.NoFrameAfterInPoint, controller.Snapshot.Cue.Error);
        Assert.False(controller.Snapshot.CanTake);
    }

    [Fact]
    public async Task SetInPoint_ReprepareTheCuedAsset()
    {
        var controller = CreateController();
        await controller.PrepareAsync(_a, TimeSpan.Zero);

        var result = await controller.SetInPointAsync(TwoThirtyFive);

        Assert.Equal(CueRequestResult.Ready, result);
        Assert.Equal(TwoThirtyFive, controller.Snapshot.Cue.RequestedIn);
        Assert.Equal(CueRequestResult.NoCue, await CreateController().SetInPointAsync(TwoThirtyFive));
    }

    [Fact]
    public async Task Take_WithoutTarget_IsRejected()
    {
        var controller = CreateController(withTarget: false);
        await controller.PrepareAsync(_a, TimeSpan.Zero);

        Assert.False(controller.Snapshot.CanTake);
        Assert.Equal(TakeResult.NoTarget, await controller.TakeAsync());
        Assert.Empty(_engine.Sessions);
    }

    [Fact]
    public async Task FirstTake_ConnectsThenGoesLiveAndEmptiesCue()
    {
        var controller = CreateController();
        var connect = new TaskCompletionSource();
        _engine.OnCreateSession = s => s.ConnectGate = connect;
        await controller.PrepareAsync(_a, TwoThirtyFive);

        var take = controller.TakeAsync();

        var connecting = controller.Snapshot;
        Assert.Equal(ProgramState.Connecting, connecting.State);
        Assert.False(connecting.IsOnAir);
        Assert.Equal(CueState.Ready, connecting.Cue.State);
        Assert.Empty(_engine.Sessions[0].Taken);

        connect.SetResult();
        Assert.Equal(TakeResult.Taken, await take);

        var live = controller.Snapshot;
        Assert.Equal(ProgramState.Live, live.State);
        Assert.True(live.IsOnAir);
        Assert.Equal(_a, live.ProgramAsset);
        Assert.Equal(CueState.Empty, live.Cue.State);
        Assert.Same(_engine.Prepared[0], Assert.Single(_engine.Sessions[0].Taken));
    }

    [Fact]
    public async Task Take_PressedTwice_TakesOnce()
    {
        var controller = await CreateLiveAsync(_a);
        var gate = new TaskCompletionSource();
        _engine.Sessions[0].TakeGate = gate;
        await controller.PrepareAsync(_b, TwoThirtyFive);

        var first = controller.TakeAsync();
        var second = controller.TakeAsync();
        gate.SetResult();

        Assert.Equal(TakeResult.Busy, await second);
        Assert.Equal(TakeResult.Taken, await first);
        Assert.Equal(2, _engine.Sessions[0].Taken.Count);
        Assert.Single(_engine.Sessions);
        Assert.Equal(TakeResult.NotReady, await controller.TakeAsync());
    }

    [Fact]
    public async Task Cue_CannotChangeWhileTaking()
    {
        var controller = await CreateLiveAsync(_a);
        var gate = new TaskCompletionSource();
        _engine.Sessions[0].TakeGate = gate;
        await controller.PrepareAsync(_b, TwoThirtyFive);
        var take = controller.TakeAsync();

        Assert.False(controller.Snapshot.CanEditCue);
        Assert.Equal(CueRequestResult.Busy, await controller.PrepareAsync(_a, TimeSpan.Zero));
        Assert.False(controller.ClearCue());

        gate.SetResult();
        Assert.Equal(TakeResult.Taken, await take);
        Assert.Equal(_b, controller.Snapshot.ProgramAsset);
    }

    [Fact]
    public async Task ConnectFailure_FaultsAndKeepsCue()
    {
        var controller = CreateController();
        _engine.OnCreateSession = s => s.ConnectFailure = new OutputException(OutputError.TlsFailed, "connect");
        await controller.PrepareAsync(_a, TwoThirtyFive);

        Assert.Equal(TakeResult.OutputFailed, await controller.TakeAsync());

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Faulted, snapshot.State);
        Assert.False(snapshot.IsOnAir);
        Assert.Equal(OutputError.TlsFailed, snapshot.Fault);
        Assert.Equal("connect", snapshot.FaultStage);
        Assert.Equal(CueState.Ready, snapshot.Cue.State);
        Assert.False(_engine.Prepared[0].IsDisposed);
        Assert.True(_engine.Sessions[0].IsDisposed);
        Assert.True(snapshot.CanEditSettings);

        _engine.OnCreateSession = null;
        Assert.Equal(TakeResult.Taken, await controller.TakeAsync());
        Assert.Equal(2, _engine.Sessions.Count);
        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
        Assert.Equal(OutputError.None, controller.Snapshot.Fault);
    }

    [Fact]
    public async Task FirstTake_MediaFailure_StopsSessionAndInvalidatesCue()
    {
        var controller = CreateController();
        _engine.OnCreateSession = s => s.TakeFailure = new MediaException(MediaError.DecodeFailed);
        await controller.PrepareAsync(_a, TimeSpan.Zero);

        Assert.Equal(TakeResult.MediaFailed, await controller.TakeAsync());

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Idle, snapshot.State);
        Assert.Equal(CueState.Invalid, snapshot.Cue.State);
        Assert.Equal(MediaError.DecodeFailed, snapshot.Cue.Error);
        Assert.Equal(1, _engine.Sessions[0].StopCalls);
        Assert.True(_engine.Sessions[0].IsDisposed);
    }

    [Fact]
    public async Task PrepareWhileLive_DoesNotTouchProgram()
    {
        var controller = await CreateLiveAsync(_a);
        var session = _engine.Sessions[0];

        await controller.PrepareAsync(_b, TwoThirtyFive);
        await controller.SetInPointAsync(TimeSpan.FromSeconds(10));
        controller.ClearCue();
        await controller.PrepareAsync(_b, TwoThirtyFive);

        Assert.Single(session.Taken);
        Assert.Equal(_a, controller.Snapshot.ProgramAsset);
        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
    }

    [Fact]
    public async Task CutWhileLive_SwitchesOnSameSession()
    {
        var controller = await CreateLiveAsync(_a);
        await controller.PrepareAsync(_b, TwoThirtyFive);

        Assert.Equal(TakeResult.Taken, await controller.TakeAsync());

        var snapshot = controller.Snapshot;
        Assert.Single(_engine.Sessions);
        Assert.Equal(1, _engine.Sessions[0].ConnectCalls);
        Assert.Equal(_b, snapshot.ProgramAsset);
        Assert.Equal(ProgramState.Live, snapshot.State);
        Assert.Equal(CueState.Empty, snapshot.Cue.State);
    }

    [Fact]
    public async Task CutMediaFailure_KeepsCurrentProgram()
    {
        var controller = await CreateLiveAsync(_a);
        await controller.PrepareAsync(_b, TwoThirtyFive);
        _engine.Sessions[0].TakeFailure = new MediaException(MediaError.ReadFailed);

        Assert.Equal(TakeResult.MediaFailed, await controller.TakeAsync());

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Live, snapshot.State);
        Assert.Equal(_a, snapshot.ProgramAsset);
        Assert.Equal(CueState.Invalid, snapshot.Cue.State);
        Assert.Equal(MediaError.ReadFailed, snapshot.Cue.Error);
        Assert.False(_engine.Sessions[0].IsDisposed);
    }

    [Fact]
    public async Task CutOutputFailure_FaultsAndPreparesCueAgain()
    {
        var controller = await CreateLiveAsync(_a);
        var session = _engine.Sessions[0];
        session.LastSentPosition = new ProgramPosition(_a, TimeSpan.FromSeconds(42));
        await controller.PrepareAsync(_b, TwoThirtyFive);
        session.TakeFailure = new OutputException(OutputError.WriteFailed, "write");

        Assert.Equal(TakeResult.OutputFailed, await controller.TakeAsync());
        await controller.PendingPreparation;

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Faulted, snapshot.State);
        Assert.Equal(OutputError.WriteFailed, snapshot.Fault);
        Assert.Equal(new ProgramPosition(_a, TimeSpan.FromSeconds(42)), snapshot.RecoveryCandidate);
        Assert.Equal(CueState.Ready, snapshot.Cue.State);
        Assert.Equal(_b, snapshot.Cue.Asset);
        Assert.Equal(TwoThirtyFive, snapshot.Cue.RequestedIn);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task EndOfMedia_HoldsAndStaysOnAir()
    {
        var controller = await CreateLiveAsync(_a);

        _engine.Sessions[0].Raise(ProgramEventKind.EndOfMedia);

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Holding, snapshot.State);
        Assert.True(snapshot.IsOnAir);
        Assert.Equal(ProgramEventKind.EndOfMedia, snapshot.HoldReason?.Kind);

        await controller.PrepareAsync(_b, TimeSpan.Zero);
        Assert.Equal(TakeResult.Taken, await controller.TakeAsync());
        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
        Assert.Null(controller.Snapshot.HoldReason);
    }

    [Fact]
    public async Task EndOfPreviousClipDuringCut_IsIgnored()
    {
        var controller = await CreateLiveAsync(_a);
        var session = _engine.Sessions[0];
        var gate = new TaskCompletionSource();
        session.TakeGate = gate;
        await controller.PrepareAsync(_b, TimeSpan.Zero);
        var take = controller.TakeAsync();

        session.Raise(ProgramEventKind.EndOfMedia, generation: 1);
        gate.SetResult();
        await take;

        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
        session.Raise(ProgramEventKind.EndOfMedia, generation: 1);
        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
        session.Raise(ProgramEventKind.ReadFailed, generation: 2);
        Assert.Equal(ProgramState.Holding, controller.Snapshot.State);
    }

    [Fact]
    public async Task FaultEvent_TurnsTallyOffAndOffersRecoveryPoint()
    {
        var controller = await CreateLiveAsync(_a);
        var session = _engine.Sessions[0];
        session.LastSentPosition = new ProgramPosition(_a, TimeSpan.FromSeconds(75));
        await controller.PrepareAsync(_b, TwoThirtyFive);

        session.Raise(ProgramEventKind.Faulted, outputError: OutputError.TimedOut);

        var snapshot = controller.Snapshot;
        Assert.Equal(ProgramState.Faulted, snapshot.State);
        Assert.False(snapshot.IsOnAir);
        Assert.Equal(OutputError.TimedOut, snapshot.Fault);
        Assert.Equal(TimeSpan.FromSeconds(75), snapshot.RecoveryCandidate?.Position);
        Assert.Equal(CueState.Ready, snapshot.Cue.State);
        await TestAssets.Eventually(() => session.IsDisposed);
        Assert.Equal(0, session.StopCalls);
    }

    [Fact]
    public async Task Stop_GoesIdleAndKeepsCue()
    {
        var controller = await CreateLiveAsync(_a);
        await controller.PrepareAsync(_b, TwoThirtyFive);
        var states = new List<ProgramState>();
        controller.Changed += (_, _) => states.Add(controller.Snapshot.State);

        await controller.StopAsync();

        Assert.Equal([ProgramState.Stopping, ProgramState.Idle], states);
        Assert.Equal(1, _engine.Sessions[0].StopCalls);
        Assert.True(_engine.Sessions[0].IsDisposed);
        Assert.Equal(CueState.Ready, controller.Snapshot.Cue.State);
        Assert.False(_engine.Prepared[1].IsDisposed);
        Assert.Null(controller.Snapshot.ProgramAsset);
    }

    [Fact]
    public async Task StopWhileConnecting_CancelsAndKeepsCue()
    {
        var controller = CreateController();
        _engine.OnCreateSession = s => s.ConnectGate = new TaskCompletionSource();
        await controller.PrepareAsync(_a, TwoThirtyFive);
        var take = controller.TakeAsync();

        await controller.StopAsync();

        Assert.Equal(TakeResult.Cancelled, await take);
        Assert.Equal(ProgramState.Idle, controller.Snapshot.State);
        Assert.Equal(CueState.Ready, controller.Snapshot.Cue.State);
        Assert.True(_engine.Sessions[0].IsDisposed);
    }

    [Fact]
    public async Task Settings_AreLockedFromConnectingUntilIdle()
    {
        var controller = CreateController();
        var connect = new TaskCompletionSource();
        _engine.OnCreateSession = s => s.ConnectGate = connect;
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        var lower = new OutputQuality(1500, 128);

        var take = controller.TakeAsync();
        Assert.False(controller.TryApplySettings(TestAssets.Target(), lower));
        connect.SetResult();
        await take;
        Assert.False(controller.Snapshot.CanEditSettings);
        Assert.False(controller.TryApplySettings(TestAssets.Target(), lower));
        Assert.Equal(OutputQuality.Default, _engine.Sessions[0].Quality);

        await controller.StopAsync();
        Assert.True(controller.TryApplySettings(TestAssets.Target(), lower));
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        await controller.TakeAsync();
        Assert.Equal(lower, _engine.Sessions[1].Quality);
    }
}
