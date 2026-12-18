using System.Runtime.InteropServices;

namespace TallyCaster.App.Services;

/// <summary>
/// Keeps Windows from idling into sleep or turning the display off while TallyCaster runs, so a scheduled
/// start can fire on time. Windows ties the request to the calling thread: create and dispose it on the UI thread.
/// It does not stop the user from putting the PC to sleep, and the screen saver still follows Windows settings.
/// </summary>
internal sealed partial class KeepAwake : IDisposable
{
    internal const uint Continuous = 0x80000000;
    internal const uint SystemRequired = 0x00000001;
    internal const uint DisplayRequired = 0x00000002;

    private readonly Func<uint, uint> _setState;

    public KeepAwake()
        : this(SetThreadExecutionState)
    {
    }

    internal KeepAwake(Func<uint, uint> setState)
    {
        _setState = setState;
        IsActive = setState(Continuous | SystemRequired | DisplayRequired) != 0;
    }

    /// <summary>False if Windows rejected the request. The PC then follows its power settings.</summary>
    public bool IsActive { get; private set; }

    public void Dispose()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        _ = _setState(Continuous);
    }

    // Returns the previous state, or 0 on failure. A thread that never called it reports ES_CONTINUOUS.
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
