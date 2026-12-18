using TallyCaster.App.Localization;
using TallyCaster.App.Views;
using TallyCaster.Core;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

public sealed class ScheduledStartTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 18, 14, 59, 58, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
    }

    private readonly Clock _clock = new();
    private readonly MediaAsset _clip = TestAssets.Create("Opening", TimeSpan.FromMinutes(3));

    private async Task ArmAsync(AppHarness app)
    {
        await app.Main.InitializeAsync();
        app.Apply();
        await app.Main.Playlist.EnqueueAsync(_clip, TimeSpan.FromSeconds(7));
        app.Prompt.ScheduledTime = _clock.Now.AddSeconds(1);
        app.Main.ScheduleCommand.Execute(null);
        Assert.True(app.Main.IsScheduled);
    }

    [Fact]
    public async Task Schedule_UsesLocalSecondsAndTakesOnlyOnceEvenWithAutoAdvanceOff()
    {
        await using var app = new AppHarness(clock: _clock);
        await app.Main.InitializeAsync();
        app.Main.Playlist.AutoAdvance = false;
        await app.Main.Playlist.EnqueueAsync(_clip, TimeSpan.FromSeconds(7));
        Assert.False(app.Main.ScheduleCommand.CanExecute(null));
        app.Apply();
        var date = new DateTime(2026, 12, 18);
        Assert.Null(ScheduleDialog.ResolveStart(date, 23, 59, 58, _clock));
        app.Prompt.ScheduledTime = ScheduleDialog.ResolveStart(date, 23, 59, 59, _clock);
        app.Main.ScheduleCommand.Execute(null);
        Assert.Contains("2026-12-18 23:59:59 +09:00", app.Main.StatusDetail);
        Assert.DoesNotContain("dummy-key", app.Main.StatusDetail);

        _clock.Now = _clock.Now.AddMilliseconds(999);
        app.Main.Tick();
        Assert.Empty(app.Engine.Sessions);
        _clock.Now = _clock.Now.AddMilliseconds(1);
        app.Main.Tick();
        app.Main.Tick();
        await TestAssets.Eventually(() => app.Main.Playlist.IsEmpty);

        Assert.False(app.Main.IsScheduled);
        Assert.Equal(ProgramState.Live, app.Main.State);
        var taken = Assert.Single(Assert.Single(app.Engine.Sessions).Taken);
        Assert.Same(_clip, taken.Asset);
        Assert.Equal(TimeSpan.FromSeconds(7), taken.RequestedIn);
        Assert.Empty(app.Prompt.Questions);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("close")]
    [InlineData("target")]
    [InlineData("cue")]
    [InlineData("missed")]
    public async Task Schedule_DisarmedOrMissed_DoesNotConnect(string reason)
    {
        await using var app = new AppHarness(clock: _clock);
        await ArmAsync(app);
        switch (reason)
        {
            case "cancel":
                app.Main.CancelScheduleCommand.Execute(null);
                break;
            case "close":
                app.Prompt.Answers.Enqueue(false);
                Assert.False(app.Main.ConfirmClose());
                Assert.True(app.Main.IsScheduled);
                Assert.True(app.Main.ConfirmClose());
                break;
            case "target":
                app.Apply(key: "different-key");
                break;
            case "cue":
                await app.Main.Playlist.SetInPointAsync(TimeSpan.Zero);
                break;
            case "missed":
                _clock.Now = _clock.Now.AddMinutes(1);
                break;
        }

        _clock.Now = _clock.Now.AddSeconds(1);
        app.Main.Tick();
        Assert.False(app.Main.IsScheduled);
        Assert.Empty(app.Engine.Sessions);
        Assert.Single(app.Main.Playlist.Items);
        if (reason is "target" or "cue" or "missed")
            Assert.Equal(UiText.Get(reason == "missed" ? "Schedule_Missed" : "Schedule_Changed"), app.Main.ScheduleNotice);
    }

    [Fact]
    public async Task ManualTakeBeforeStart_DoesNotRestartAfterStop()
    {
        await using var app = new AppHarness(clock: _clock);
        await ArmAsync(app);
        await app.Main.Playlist.EnqueueAsync(_clip, TimeSpan.Zero);
        Assert.True(app.Main.IsScheduled);
        await app.Main.Cue.TakeCommand.ExecuteAsync();
        Assert.False(app.Main.IsScheduled);
        Assert.False(app.Main.ScheduleCommand.CanExecute(null));
        await app.Main.StopAsync();
        _clock.Now = _clock.Now.AddSeconds(1);
        app.Main.Tick();
        Assert.Single(app.Engine.Sessions);
        Assert.Single(app.Main.Playlist.Items);
    }

    [Fact]
    public async Task ScheduledConnectionFailure_KeepsHeadWithoutRetrying()
    {
        await using var app = new AppHarness(clock: _clock);
        await ArmAsync(app);
        app.Engine.OnCreateSession = session => session.ConnectFailure = new OutputException(OutputError.TimedOut, "connect");
        _clock.Now = _clock.Now.AddSeconds(1);
        app.Main.Tick();
        await TestAssets.Eventually(() => !app.Main.Playlist.SendHeadCommand.IsRunning);
        app.Main.Tick();
        Assert.Equal(ProgramState.Faulted, app.Main.State);
        Assert.Single(app.Main.Playlist.Items);
        Assert.Single(app.Engine.Sessions);
        Assert.False(app.Main.IsScheduled);
    }
}
