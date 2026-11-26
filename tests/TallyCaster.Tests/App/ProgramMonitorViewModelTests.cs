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
}
