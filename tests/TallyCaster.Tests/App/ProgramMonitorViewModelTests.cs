using TallyCaster.App.Localization;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

/// <summary>The program monitor's tally, overlay and measurements (REQ-006, REQ-007, REQ-009).</summary>
public sealed class ProgramMonitorViewModelTests
{
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(1));

    private static PlayoutSnapshot Snapshot(ProgramState state, MediaAsset? program = null) => new(
        state, CueStatus.Empty(0), false, true, OutputQuality.Default, program, null, OutputError.None, null, null);

    private ProgramStatus Status(int? measuredKbps = 2058, bool aboveTarget = false, double? level = -12) => new(
        _a, TimeSpan.FromSeconds(5), false, level, OutputQuality.Default, measuredKbps, aboveTarget);

    [Fact]
    public void Idle_ShowsNotSendingAndNoTally()
    {
        var vm = new ProgramMonitorViewModel();

        vm.Update(Snapshot(ProgramState.Idle), null);

        Assert.False(vm.IsOnAir);
        Assert.Equal(UiText.Get("Program_NotSending"), vm.OverlayText);
        Assert.Equal(UiText.Describe(ProgramState.Idle), vm.TallyText);
        Assert.Equal(string.Empty, vm.DetailText);
    }

    [Fact]
    public void Live_ShowsTallyClipAndMeasuredBitrate()
    {
        using var culture = CultureScope.Use("en-US");
        var vm = new ProgramMonitorViewModel();

        vm.Update(Snapshot(ProgramState.Live, _a), Status(aboveTarget: true));

        Assert.True(vm.IsOnAir);
        Assert.Null(vm.OverlayText);
        Assert.Equal(UiText.Get("Status_OnAir"), vm.TallyText);
        Assert.Equal("A.mp4", vm.ClipName);
        Assert.Equal("0:05 · 0:55 left", vm.PositionText);
        Assert.Equal("720p · 30 fps · 2,000 / 128 kbps · video measured 2,058 kbps", vm.DetailText);
        Assert.True(vm.IsAboveTarget);
        Assert.Equal(-12, vm.AudioLevel);
    }

    [Fact]
    public void BeforeTheFirstMeasurement_SaysMeasuring()
    {
        using var culture = CultureScope.Use("ja-JP");
        var vm = new ProgramMonitorViewModel();

        vm.Update(Snapshot(ProgramState.Live, _a), Status(measuredKbps: null, level: null));

        Assert.Equal("720p · 30 fps · 2,000 / 128 kbps · 映像実測 計測中", vm.DetailText);
        Assert.False(vm.IsAboveTarget);
        Assert.Equal(ProgramMonitorViewModel.MeterFloorDbfs, vm.AudioLevel);
    }

    [Theory]
    [InlineData(-90, ProgramMonitorViewModel.MeterFloorDbfs)]
    [InlineData(3, 0)]
    public void AudioLevel_IsClampedToTheMeter(double dbfs, double expected)
    {
        var vm = new ProgramMonitorViewModel();

        vm.Update(Snapshot(ProgramState.Live, _a), Status(level: dbfs));

        Assert.Equal(expected, vm.AudioLevel);
    }

    [Fact]
    public void AfterAFault_KeepsTheLastClipUntilIdle()
    {
        var vm = new ProgramMonitorViewModel();
        vm.Update(Snapshot(ProgramState.Live, _a), Status(aboveTarget: true));

        vm.Update(Snapshot(ProgramState.Faulted, _a), Status(aboveTarget: true));

        Assert.False(vm.IsOnAir);
        Assert.Equal(UiText.Get("Status_Disconnected"), vm.OverlayText);
        Assert.Equal("A.mp4", vm.ClipName);
        Assert.False(vm.IsAboveTarget);
        Assert.Equal(string.Empty, vm.DetailText);

        vm.Update(Snapshot(ProgramState.Idle), null);

        Assert.Equal(string.Empty, vm.ClipName);
        Assert.Equal(string.Empty, vm.PositionText);
    }

    [Fact]
    public async Task Transport_OptInAppliesOnlyToTheDisplayedTakeAndDoesNotTouchTheCue()
    {
        FakeEngine engine = new();
        await using PlayoutController controller = new(engine, OutputQuality.Default);
        controller.TryApplySettings(TestAssets.Target(), OutputQuality.Default);
        var vm = new ProgramMonitorViewModel(controller);
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        await controller.TakeAsync();
        vm.Update(controller.Snapshot, controller.ProgramStatus);
        long first = controller.Snapshot.ProgramTakeId;

        Assert.False(vm.TransportEnabled);
        Assert.False(vm.PauseCommand.CanExecute(null));
        Assert.False(await controller.TransportAsync(first, ProgramTransport.Pause));
        vm.TransportEnabled = true;
        await controller.PrepareAsync(_a, TimeSpan.FromSeconds(5));
        var cue = controller.Snapshot.Cue;
        await vm.PauseCommand.ExecuteAsync();
        Assert.True(vm.IsPaused);
        Assert.True(vm.PlayCommand.CanExecute(null));
        Assert.Equal(cue, controller.Snapshot.Cue);

        await controller.TakeAsync(); // Same file, same session. Simulate a delayed UI refresh.
        await vm.RewindCommand.ExecuteAsync();
        Assert.Equal([ProgramTransport.Pause], Assert.Single(engine.Sessions).TransportCalls);
        Assert.False(vm.TransportEnabled);
        Assert.False(vm.IsPaused);
        await controller.StopAsync();
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        await controller.TakeAsync();
        Assert.False(await controller.TransportAsync(first, ProgramTransport.Pause));
        vm.Update(controller.Snapshot, controller.ProgramStatus);
        Assert.False(vm.PauseCommand.CanExecute(null));
    }

    [Fact]
    public async Task Transport_SeekFailureReportsSafeLocalizedReasonAndLeavesProgramPaused()
    {
        using var culture = CultureScope.Use("ja-JP");
        FakeEngine engine = new();
        await using PlayoutController controller = new(engine, OutputQuality.Default);
        controller.TryApplySettings(TestAssets.Target(), OutputQuality.Default);
        await controller.PrepareAsync(_a, TimeSpan.Zero);
        await controller.TakeAsync();
        var vm = new ProgramMonitorViewModel(controller);
        vm.Update(controller.Snapshot, controller.ProgramStatus);
        vm.TransportEnabled = true;
        await vm.PauseCommand.ExecuteAsync();
        engine.Sessions[0].TransportFailure = new MediaException(MediaError.FileChanged);
        List<string?> errors = [];
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.TransportErrorText) && vm.TransportErrorText is not null)
            {
                errors.Add(vm.TransportErrorText);
            }
        };

        await vm.FastForwardCommand.ExecuteAsync();
        await vm.FastForwardCommand.ExecuteAsync();

        Assert.Equal(2, errors.Count);
        Assert.Equal(UiText.Format("Transport_Failed", UiText.Get("Transport_FastForward"), UiText.Describe(MediaError.FileChanged)), errors[0]);
        Assert.True(vm.IsPaused);
        Assert.Equal(ProgramState.Live, controller.Snapshot.State);
        Assert.True(vm.PlayCommand.CanExecute(null));
    }
}
