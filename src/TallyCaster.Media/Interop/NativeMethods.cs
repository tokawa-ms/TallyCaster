using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TallyCaster.Media.Interop;

/// <summary>Status codes from <c>native\media_bridge\media_bridge.h</c>.</summary>
internal enum NativeStatus
{
    Ok = 0,
    Eof = 1,
    InvalidArgument = -1,
    OutOfMemory = -2,
    MediaFoundationUnavailable = -10,
    FileNotFound = -11,
    AccessDenied = -12,
    UnsupportedContainer = -13,
    NoVideo = -14,
    UnsupportedVideoCodec = -15,
    UnsupportedVideoFormat = -16,
    UnsupportedAudioCodec = -17,
    Hdr = -18,
    Protected = -19,
    NotSeekable = -20,
    NoFrameAfterIn = -21,
    DecodeFailed = -22,
    ReadFailed = -23,
    Runtime = -40,
    EncoderUnavailable = -41,
    EncoderFailed = -42,
    AudioConfig = -43,
    HostNotFound = -44,
    Connect = -45,
    Tls = -46,
    PublishRejected = -47,
    Timeout = -48,
    Write = -49,
    Cancelled = -50,
    Unknown = -99,
}

internal enum NativeStage
{
    None = 0,
    Encoder = 1,
    Resolve = 2,
    Connect = 3,
    Header = 4,
    Write = 5,
    Close = 6,
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeError
{
    public int Status;
    public int Stage;
    public int Native;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeProbeInfo
{
    public long Duration;
    public int Width;
    public int Height;
    public int CodedWidth;
    public int CodedHeight;
    public int FrameRateNum;
    public int FrameRateDen;
    public int PixelAspectNum;
    public int PixelAspectDen;
    public int Rotation;
    public int H264Profile;
    public int HasAudio;
    public int AudioSampleRate;
    public int AudioChannels;
    public int Seekable;
    public int Reserved;
    public long FirstVideoTime;
    public long FirstAudioTime;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeTiming
{
    public long VideoOffset;
    public long AudioOffset;
    public long FirstVideoTime;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativePublisherConfig
{
    public byte* Url;
    public byte* RtmpApp;
    public byte* RtmpPlaypath;
    public byte* RtmpTcurl;
    public int VideoKbps;
    public int AudioKbps;
    public int ConnectTimeoutMs;
    public int WriteTimeoutMs;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeWriteStats
{
    public long VideoBytes;
    public int VideoPackets;
    public int AudioPackets;
}

internal static unsafe partial class NativeMethods
{
    public const string Library = "TallyCaster.MediaBridge";
    public const int AbiVersion = 1;

    public const int ProgramWidth = Core.ProgramStill.Width;
    public const int ProgramHeight = Core.ProgramStill.Height;
    public const int FrameBytes = ProgramWidth * ProgramHeight * 3 / 2;
    public const int FramesPerSecond = 30;
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int SamplesPerFrame = SampleRate / FramesPerSecond;

    [LibraryImport(Library)]
    public static partial int tcm_abi_version();

    [LibraryImport(Library)]
    public static partial int tcm_mf_startup(out int native);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int tcm_probe(string path, out NativeProbeInfo info, out int native);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int tcm_reader_open(
        string path, in NativeTiming timing, int withAudio, out ReaderHandle reader, out int native);

    [LibraryImport(Library)]
    public static partial int tcm_reader_seek(ReaderHandle reader, long clipTime, out long effectiveTime, out int native);

    [LibraryImport(Library)]
    public static partial int tcm_reader_pull(
        ReaderHandle reader, long clipPosition, byte* nv12, short* pcm, int samples, out long frameTime, out int native);

    [LibraryImport(Library)]
    public static partial void tcm_reader_close(nint reader);

    [LibraryImport(Library)]
    public static partial int tcm_runtime_describe(byte* buffer, int capacity);

    [LibraryImport(Library)]
    public static partial int tcm_scaler_create(int width, int height, out ScalerHandle scaler);

    [LibraryImport(Library)]
    public static partial int tcm_scaler_to_bgra(ScalerHandle scaler, byte* nv12, byte* bgra, int stride);

    [LibraryImport(Library)]
    public static partial void tcm_scaler_free(nint scaler);

    [LibraryImport(Library)]
    public static partial int tcm_pub_create(in NativePublisherConfig config, out PublisherHandle publisher);

    [LibraryImport(Library)]
    public static partial int tcm_pub_connect(PublisherHandle publisher, out NativeError error);

    [LibraryImport(Library)]
    public static partial int tcm_pub_write(
        PublisherHandle publisher,
        byte* nv12,
        short* pcm,
        int samples,
        long frameIndex,
        int forceKeyframe,
        out NativeWriteStats stats,
        out NativeError error);

    [LibraryImport(Library)]
    public static partial void tcm_pub_cancel(PublisherHandle publisher);

    [LibraryImport(Library)]
    public static partial int tcm_pub_close(PublisherHandle publisher, int flush, out NativeError error);

    [LibraryImport(Library)]
    public static partial void tcm_pub_free(nint publisher);
}

internal sealed class ReaderHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public ReaderHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.tcm_reader_close(handle);
        return true;
    }
}

internal sealed class ScalerHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public ScalerHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.tcm_scaler_free(handle);
        return true;
    }
}

internal sealed class PublisherHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public PublisherHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.tcm_pub_free(handle);
        return true;
    }
}
