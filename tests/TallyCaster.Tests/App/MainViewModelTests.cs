using TallyCaster.App.Localization;
using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

/// <summary>The main window's confirmations (REQ-003, REQ-007), status bar and startup check (CON-004).</summary>
public sealed class MainViewModelTests
{
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(5));
    private readonly MediaAsset _b = TestAssets.Create("B", TimeSpan.FromMinutes(5));

    [Fact]
    public async Task FailedStartupCheck_ExplainsAndBlocksTake()
    {
        await using var app = new AppHarness(_ => Task.FromResult(new EngineStatus(EngineHealth.EncoderUnavailable)));
        await app.Main.InitializeAsync();
        app.Apply();
        await app.Main.Playlist.EnqueueAsync(_a, TimeSpan.Zero);

        Assert.True(app.Controller.Snapshot.CanTake);
        Assert.False(app.Main.IsEngineReady);
        Assert.Equal(UiText.Format("Engine_Blocked", UiText.Describe(EngineHealth.EncoderUnavailable)), app.Main.EngineText);
        Assert.False(app.Main.Cue.TakeCommand.CanExecute(null));
    }

    [Fact]
    public async Task StartupCheckThatThrows_CountsAsFailed()
    {
        await using var app = new AppHarness(_ => throw new DllNotFoundException("tallycaster_native"));

        await app.Main.InitializeAsync();

        Assert.False(app.Main.IsEngineReady);
        Assert.Equal(UiText.Format("Engine_Blocked", UiText.Describe(EngineHealth.SelfTestFailed)), app.Main.EngineText);
    }

    [Fact]
    public async Task AddingFromPool_CuesFirstClipAndAppendsWithoutReplacingIt()
    {
        await using var app = new AppHarness();

        var pool = app.Main.Pool;
        await pool.AddAsync([_a.Path, _b.Path]);
        pool.EnqueueCommand.Execute(null);
        pool.Enqueue(pool.Items[1]);

        Assert.Empty(app.Prompt.Questions);
        Assert.Equal(["A.mp4", "B.mp4"], app.Main.Playlist.Items.Select(item => item.Name));
        Assert.Equal("A.mp4", app.Main.Cue.ClipName);
        Assert.Single(app.Engine.Prepared);
        Assert.Empty(app.Engine.Sessions);
    }

    [Fact]
    public async Task StatusBar_FollowsTheProgram()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);

        Assert.True(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_Live", "rtmps://ingest.example.test"), app.Main.StatusDetail);

        app.Engine.Sessions[0].Raise(ProgramEventKind.EndOfMedia);

        Assert.True(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_HoldingEnd", "A.mp4"), app.Main.StatusDetail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_AsksFirst(bool answer)
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        app.Prompt.Answers.Enqueue(answer);

        await app.Main.StopCommand.ExecuteAsync();

        Assert.Equal([UiText.Get("Confirm_Stop")], app.Prompt.Questions);
        Assert.Equal(answer ? ProgramState.Idle : ProgramState.Live, app.Main.State);
        Assert.Equal(answer ? 1 : 0, app.Engine.Sessions[0].StopCalls);
    }

    [Fact]
    public async Task Close_AsksOnlyWhileSending()
    {
        await using var app = new AppHarness();
        Assert.True(app.Main.ConfirmClose());
        Assert.Empty(app.Prompt.Questions);

        await app.GoLiveAsync(_a);
        app.Prompt.Answers.Enqueue(false);

        Assert.False(app.Main.ConfirmClose());
        Assert.Equal([UiText.Get("Confirm_ExitWhileLive")], app.Prompt.Questions);
    }

    [Fact]
    public async Task AfterAFault_OffersToCueTheLastSentPosition()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        await app.Main.Playlist.EnqueueAsync(_b, TimeSpan.Zero);
        var session = app.Engine.Sessions[0];
        session.LastSentPosition = new ProgramPosition(_a, TimeSpan.FromSeconds(161));

        session.Raise(ProgramEventKind.Faulted, outputError: OutputError.TimedOut);

        Assert.False(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_Faulted", UiText.Describe(OutputError.TimedOut)), app.Main.StatusDetail);
        Assert.Equal(UiText.Format("Status_Recovery", "A.mp4", "2:41"), app.Main.RecoveryText);

        await app.Main.CueRecoveryCommand.ExecuteAsync();

        Assert.Equal(_a, app.Controller.Snapshot.Cue.Asset);
        Assert.Equal(TimeSpan.FromSeconds(161), app.Controller.Snapshot.Cue.RequestedIn);
        Assert.Equal([_a.Name, _b.Name], app.Main.Playlist.Items.Select(i => i.Name));
    }
}
