using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

/// <summary>
/// Shows the latest frame of a <see cref="MonitorFrameSlot"/>. <see cref="Update"/> runs on the UI thread from a
/// timer; frames that arrive faster than the UI draws are skipped by the slot, never queued.
/// </summary>
public sealed class FrameSurface(MonitorFrameSlot slot)
{
    private long _sequence;

    public WriteableBitmap Bitmap { get; } = new(
        MonitorFrameSlot.Width, MonitorFrameSlot.Height, 96, 96, PixelFormats.Bgra32, null);

    public bool Update()
    {
        Bitmap.Lock();
        try
        {
            if (!slot.TryCopyLatest(ref _sequence, Bitmap.BackBuffer, Bitmap.BackBufferStride))
            {
                return false;
            }

            Bitmap.AddDirtyRect(new Int32Rect(0, 0, MonitorFrameSlot.Width, MonitorFrameSlot.Height));
            return true;
        }
        finally
        {
            Bitmap.Unlock();
        }
    }
}
