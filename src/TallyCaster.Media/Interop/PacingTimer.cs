using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TallyCaster.Media.Interop;

/// <summary>Sleeps until a <see cref="Stopwatch"/> timestamp using a high-resolution waitable timer.</summary>
internal sealed partial class PacingTimer : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private nint _handle;

    public PacingTimer()
    {
        _handle = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
    }

    public void WaitUntil(long timestamp)
    {
        long remaining = timestamp - Stopwatch.GetTimestamp();
        if (remaining <= 0)
        {
            return;
        }

        long due = -(long)((Int128)remaining * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        if (due < 0 && _handle != 0 && SetWaitableTimer(_handle, in due, 0, 0, 0, false))
        {
            _ = WaitForSingleObject(_handle, Infinite);
            return;
        }

        Thread.Sleep(TimeSpan.FromTicks(-due));
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            _ = CloseHandle(_handle);
            _handle = 0;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(
        nint timer, in long dueTime, int period, nint completionRoutine, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
