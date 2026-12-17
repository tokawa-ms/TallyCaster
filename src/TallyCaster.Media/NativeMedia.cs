using System.Text;
using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>Components of the linked FFmpeg runtime, as reported by <c>tcm_runtime_describe</c> (TEST-001).</summary>
public sealed record RuntimeDescription(
    string Version,
    string Configuration,
    IReadOnlyDictionary<string, string> Licenses,
    IReadOnlyList<string> Encoders,
    IReadOnlyList<string> Decoders,
    IReadOnlyList<string> Parsers,
    IReadOnlyList<string> Muxers,
    IReadOnlyList<string> Demuxers,
    IReadOnlyList<string> InputProtocols,
    IReadOnlyList<string> OutputProtocols,
    IReadOnlyList<string> BitstreamFilters)
{
    internal static RuntimeDescription Parse(string text)
    {
        string version = string.Empty;
        string configuration = string.Empty;
        Dictionary<string, string> licenses = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> lists = new(StringComparer.Ordinal);
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int space = line.IndexOf(' ', StringComparison.Ordinal);
            string kind = space < 0 ? line : line[..space];
            string value = space < 0 ? string.Empty : line[(space + 1)..];
            switch (kind)
            {
                case "version":
                    version = value;
                    break;
                case "configuration":
                    configuration = value;
                    break;
                case "license":
                    int split = value.IndexOf(' ', StringComparison.Ordinal);
                    if (split > 0)
                    {
                        licenses[value[..split]] = value[(split + 1)..];
                    }

                    break;
                default:
                    if (!lists.TryGetValue(kind, out List<string>? list))
                    {
                        lists[kind] = list = [];
                    }

                    list.Add(value);
                    break;
            }
        }

        IReadOnlyList<string> Get(string kind) => lists.TryGetValue(kind, out List<string>? l) ? l : [];
        return new RuntimeDescription(
            version, configuration, licenses, Get("encoder"), Get("decoder"), Get("parser"), Get("muxer"),
            Get("demuxer"), Get("protocol-in"), Get("protocol-out"), Get("bsf"));
    }
}

internal static class MediaRuntime
{
    /// <summary>Loads the bridge and checks its ABI version. Throws <see cref="OutputException"/> when unusable.</summary>
    public static void EnsureLoaded()
    {
        int version;
        try
        {
            version = NativeMethods.tcm_abi_version();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new OutputException(OutputError.RuntimeUnavailable, "load");
        }

        if (version != NativeMethods.AbiVersion)
        {
            throw new OutputException(OutputError.RuntimeUnavailable, "load", version);
        }
    }

    public static unsafe RuntimeDescription Describe()
    {
        EnsureLoaded();
        int needed = NativeMethods.tcm_runtime_describe(null, 0);
        byte[] buffer = new byte[Math.Max(needed, 1)];
        fixed (byte* p = buffer)
        {
            needed = NativeMethods.tcm_runtime_describe(p, buffer.Length);
        }

        int length = Array.IndexOf(buffer, (byte)0);
        return RuntimeDescription.Parse(Encoding.UTF8.GetString(buffer, 0, length < 0 ? buffer.Length : length));
    }
}

/// <summary>A Media Foundation Source Reader that produces program frames for one clip.</summary>
internal sealed class ClipReader : IDisposable
{
    private readonly ReaderHandle _handle;

    private ClipReader(ReaderHandle handle, MediaAsset asset, bool withAudio)
    {
        _handle = handle;
        Asset = asset;
        WithAudio = withAudio;
    }

    public MediaAsset Asset { get; }

    public bool WithAudio { get; }

    public static ClipReader OpenVideo(MediaAsset asset)
    {
        MediaEngine.VerifyUnchanged(asset);
        int started = MediaEngine.EnsureMediaFoundation(out int native);
        if (started != (int)NativeStatus.Ok)
        {
            throw new MediaException(MediaError.MediaFoundationUnavailable, native);
        }

        return Open(asset, withAudio: false);
    }

    /// <summary>Opens the clip. Throws <see cref="MediaException"/>.</summary>
    public static ClipReader Open(MediaAsset asset, bool withAudio)
    {
        NativeTiming timing = new()
        {
            VideoOffset = asset.Timing.VideoOffset.Ticks,
            AudioOffset = asset.Timing.AudioOffset.Ticks,
            FirstVideoTime = asset.Timing.FirstVideoTime.Ticks,
        };
        int status = NativeMethods.tcm_reader_open(asset.Path, in timing, withAudio ? 1 : 0, out ReaderHandle handle, out int native);
        if (status != (int)NativeStatus.Ok)
        {
            handle.Dispose();
            throw NativeErrors.MediaFailure(status, native);
        }

        return new ClipReader(handle, asset, withAudio);
    }

    /// <summary>Seeks to the first frame at or after <paramref name="clipTime"/> and pre-rolls. Returns its time.</summary>
    public TimeSpan Seek(TimeSpan clipTime)
    {
        int status = NativeMethods.tcm_reader_seek(_handle, clipTime.Ticks, out long effective, out int native);
        if (status != (int)NativeStatus.Ok)
        {
            throw NativeErrors.MediaFailure(status, native);
        }

        return TimeSpan.FromTicks(effective);
    }

    /// <summary>
    /// Fills <paramref name="nv12"/> (and <paramref name="pcm"/> when given) for <paramref name="clipPosition"/>.
    /// Returns <see cref="NativeStatus.Ok"/>, <see cref="NativeStatus.Eof"/> or an error status.
    /// </summary>
    public unsafe int Pull(TimeSpan clipPosition, byte[] nv12, short[]? pcm, out TimeSpan frameTime, out int native)
    {
        if (nv12.Length < NativeMethods.FrameBytes)
        {
            throw new ArgumentException("Buffer too small.", nameof(nv12));
        }

        int samples = pcm is null ? 0 : pcm.Length / NativeMethods.Channels;
        long time;
        int status;
        fixed (byte* frame = nv12)
        fixed (short* audio = pcm)
        {
            status = NativeMethods.tcm_reader_pull(_handle, clipPosition.Ticks, frame, audio, samples, out time, out native);
        }

        frameTime = TimeSpan.FromTicks(time);
        return status;
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>Converts program frames to BGRA for monitors and thumbnails.</summary>
internal sealed class MonitorScaler : IDisposable
{
    private readonly ScalerHandle _handle;

    public MonitorScaler() : this(MonitorFrameSlot.Width, MonitorFrameSlot.Height) { }

    private MonitorScaler(int width, int height)
    {
        int status = NativeMethods.tcm_scaler_create(width, height, out _handle);
        if (status != (int)NativeStatus.Ok)
        {
            _handle.Dispose();
            throw new OutputException(OutputError.RuntimeUnavailable, "monitor", status);
        }
    }

    public void Render(ReadOnlySpan<byte> nv12, MonitorFrameSlot slot)
    {
        Scale(nv12, slot.WriteBuffer, MonitorFrameSlot.Stride);
        slot.Publish();
    }

    public static byte[] Thumbnail(ReadOnlySpan<byte> nv12)
    {
        using var scaler = new MonitorScaler(MediaEngine.ThumbnailWidth, MediaEngine.ThumbnailHeight);
        const int stride = MediaEngine.ThumbnailWidth * 4;
        byte[] pixels = new byte[stride * MediaEngine.ThumbnailHeight];
        int status = scaler.Scale(nv12, pixels, stride);
        if (status != (int)NativeStatus.Ok) throw NativeErrors.MediaFailure(status, 0);
        return pixels;
    }

    private unsafe int Scale(ReadOnlySpan<byte> nv12, byte[] target, int stride)
    {
        fixed (byte* source = nv12)
        fixed (byte* bgra = target)
        {
            return NativeMethods.tcm_scaler_to_bgra(_handle, source, bgra, stride);
        }
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>One FLV publisher: the video and audio encoders, the muxer and the connection.</summary>
internal sealed class Publisher : IDisposable
{
    public const int ConnectTimeoutMs = 10_000;
    public const int WriteTimeoutMs = 5_000;

    private readonly PublisherHandle _handle;

    private Publisher(PublisherHandle handle)
    {
        _handle = handle;
    }

    /// <summary>Copies the options into the bridge. No I/O. Throws <see cref="OutputException"/>.</summary>
    public static unsafe Publisher Create(PublisherOptions options, OutputQuality quality)
    {
        MediaRuntime.EnsureLoaded();
        byte[] url = Utf8z(options.Url)!;
        byte[]? app = Utf8z(options.App);
        byte[]? playPath = Utf8z(options.PlayPath);
        byte[]? tcUrl = Utf8z(options.TcUrl);
        int status;
        PublisherHandle handle;
        fixed (byte* pUrl = url)
        fixed (byte* pApp = app)
        fixed (byte* pPlay = playPath)
        fixed (byte* pTc = tcUrl)
        {
            NativePublisherConfig config = new()
            {
                Url = pUrl,
                RtmpApp = pApp,
                RtmpPlaypath = pPlay,
                RtmpTcurl = pTc,
                VideoKbps = quality.VideoKbps,
                AudioKbps = quality.AudioKbps,
                ConnectTimeoutMs = ConnectTimeoutMs,
                WriteTimeoutMs = WriteTimeoutMs,
            };
            status = NativeMethods.tcm_pub_create(in config, out handle);
        }

        // The key was copied into native memory; clear the managed copies.
        Array.Clear(url);
        if (playPath is not null)
        {
            Array.Clear(playPath);
        }

        if (status != (int)NativeStatus.Ok)
        {
            handle.Dispose();
            throw new OutputException(NativeErrors.ToOutputError(status), "encoder", status);
        }

        return new Publisher(handle);
    }

    /// <summary>Opens the encoders, connects, publishes and writes the FLV header. Blocks.</summary>
    public void Connect(CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration registration = cancellationToken.Register(Cancel);
        int status = NativeMethods.tcm_pub_connect(_handle, out NativeError error);
        if (status != (int)NativeStatus.Ok)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw NativeErrors.OutputFailure(error);
        }
    }

    public unsafe int Write(ReadOnlySpan<byte> nv12, short[] pcm, long frameIndex, bool forceKeyframe, out NativeWriteStats stats, out NativeError error)
    {
        fixed (byte* frame = nv12)
        fixed (short* audio = pcm)
        {
            return NativeMethods.tcm_pub_write(
                _handle, frame, audio, pcm.Length / NativeMethods.Channels, frameIndex, forceKeyframe ? 1 : 0, out stats, out error);
        }
    }

    public int Close(bool flush, out NativeError error) => NativeMethods.tcm_pub_close(_handle, flush ? 1 : 0, out error);

    /// <summary>Makes the current and later blocking calls fail quickly. Safe from any thread.</summary>
    public void Cancel()
    {
        try
        {
            NativeMethods.tcm_pub_cancel(_handle);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose() => _handle.Dispose();

    private static byte[]? Utf8z(string? value)
    {
        if (value is null)
        {
            return null;
        }

        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(value) + 1];
        Encoding.UTF8.GetBytes(value, bytes);
        return bytes;
    }
}
