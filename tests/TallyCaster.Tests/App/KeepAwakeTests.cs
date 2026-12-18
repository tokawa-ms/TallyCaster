using System.Runtime.InteropServices;
using TallyCaster.App.Services;

namespace TallyCaster.Tests.App;

public sealed class KeepAwakeTests
{
    private const uint Awake = KeepAwake.SystemRequired | KeepAwake.DisplayRequired;

    [Fact]
    public void WhileHeld_WindowsKeepsTheSystemAndDisplayAwake()
    {
        using var awake = new KeepAwake();

        Assert.True(awake.IsActive);
        Assert.Equal(Awake, SystemExecutionState() & Awake);
    }

    [Fact]
    public void Dispose_ReleasesTheRequestOnce()
    {
        List<uint> calls = [];
        var awake = new KeepAwake(flags =>
        {
            calls.Add(flags);
            return KeepAwake.Continuous;
        });

        awake.Dispose();
        awake.Dispose();

        Assert.False(awake.IsActive);
        Assert.Equal([KeepAwake.Continuous | Awake, KeepAwake.Continuous], calls);
    }

    [Fact]
    public void RejectedRequest_IsReportedAndNotReleased()
    {
        int calls = 0;
        var awake = new KeepAwake(_ =>
        {
            calls++;
            return 0;
        });

        awake.Dispose();

        Assert.False(awake.IsActive);
        Assert.Equal(1, calls);
    }

    private static uint SystemExecutionState()
    {
        const int SystemExecutionStateLevel = 16;
        Assert.Equal(0u, CallNtPowerInformation(SystemExecutionStateLevel, 0, 0, out uint state, sizeof(uint)));
        return state;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, nint input, uint inputLength, out uint output, uint outputLength);
}
