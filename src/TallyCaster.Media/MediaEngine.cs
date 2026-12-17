using System.Buffers;
using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>Result of registering a file in the media pool (REQ-002).</summary>
public sealed record RegistrationResult(string Path, MediaAsset? Asset, MediaError Error, int NativeCode = 0)
{
    public bool Succeeded => Asset is not null;
}

public enum EngineHealth
{
    Ready,
    RuntimeUnavailable,
    MediaFoundationUnavailable,
    EncoderUnavailable,
    SelfTestFailed,
}

/// <summary>Outcome of the startup check (CON-004). Anything but <see cref="EngineHealth.Ready"/> forbids sending.</summary>
public sealed record EngineStatus(
    EngineHealth Health,
    MediaError MediaError = MediaError.None,
    OutputError OutputError = OutputError.None,
    int NativeCode = 0,
    RuntimeDescription? Runtime = null)
{
    public bool IsReady => Health == EngineHealth.Ready;
}

/// <summary>
/// Media services for the app: registration (probe and timing), preparation of cued clips, playout sessions,
/// the cue preview and the program monitor.
/// </summary>
public sealed class MediaEngine : IPlayoutEngine
{
    private static readonly object StartupGate = new();
    private static int s_startupStatus = 1;
    private static int s_startupNative;

    /// <summary>The program monitor (REQ-006). Every session draws the frames it encodes here.</summary>
    public MonitorFrameSlot ProgramMonitor { get; } = new();

    /// <summary>
    /// Loads the runtime, starts Media Foundation and decodes and encodes a short embedded clip
    /// (CON-004, TEST-001). Runs on a worker thread.
    /// </summary>
    public Task<EngineStatus> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Check(cancellationToken), cancellationToken);

    public Task<RegistrationResult> RegisterAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => Register(path), cancellationToken);

    public Task<IPreparedMedia> PrepareAsync(MediaAsset asset, TimeSpan inPoint, CancellationToken cancellationToken) =>
        Task.Run<IPreparedMedia>(() => Prepare(asset, inPoint, cancellationToken), cancellationToken);

    public IPlayoutSession CreateSession(IngestTarget target, OutputQuality quality)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new PlayoutSession(() => PublisherOptions.Build(target), quality, ProgramMonitor);
    }

    /// <summary>Creates a player for the cue preview with its own reader (REQ-004).</summary>
    public PreviewPlayer CreatePreview() => new();

    /// <summary>Width of a list thumbnail in pixels.</summary>
    public const int ThumbnailWidth = 64;
    /// <summary>Height of a list thumbnail in pixels.</summary>
    public const int ThumbnailHeight = 36;

    /// <summary>Reads one frame with a separate video-only reader, without moving the cue or program.</summary>
    /// <param name="asset">The registered clip.</param>
    /// <param name="position">Requested start in clip time.</param>
    /// <returns>One packed BGRA thumbnail.</returns>
    public static Task<byte[]> ReadThumbnailAsync(MediaAsset asset, TimeSpan position) => Task.Run(() =>
    {
        if (InPoint.Validate(position, asset.Duration) != InPointError.None)
            throw new MediaException(MediaError.InPointBeyondEnd);

        using var reader = ClipReader.OpenVideo(asset);
        TimeSpan effective = reader.Seek(position);
        byte[] frame = ArrayPool<byte>.Shared.Rent(NativeMethods.FrameBytes);
        try
        {
            int status = reader.Pull(effective, frame, null, out _, out int native);
            if (status != (int)NativeStatus.Ok) throw NativeErrors.MediaFailure(status, native);
            return MonitorScaler.Thumbnail(frame);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    });

    /// <summary>A session that writes the program to a local FLV file (probes and self-test).</summary>
    internal PlayoutSession CreateFileSession(string flvPath, OutputQuality quality) =>
        new(() => PublisherOptions.ForFile(flvPath), quality, ProgramMonitor);

    internal static EngineStatus Check(CancellationToken cancellationToken)
    {
        RuntimeDescription runtime;
        try
        {
            runtime = MediaRuntime.Describe();
        }
        catch (OutputException ex)
        {
            return new EngineStatus(EngineHealth.RuntimeUnavailable, OutputError: ex.Error, NativeCode: ex.NativeCode);
        }

        int status = EnsureMediaFoundation(out int native);
        if (status != (int)NativeStatus.Ok)
        {
            return new EngineStatus(EngineHealth.MediaFoundationUnavailable, MediaError.MediaFoundationUnavailable, NativeCode: native, Runtime: runtime);
        }

        if (!runtime.Encoders.Contains("h264_mf") || !runtime.Encoders.Contains("aac_mf"))
        {
            return new EngineStatus(EngineHealth.EncoderUnavailable, OutputError: OutputError.EncoderUnavailable, Runtime: runtime);
        }

        string folder = Path.Combine(Path.GetTempPath(), "TallyCaster", "selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            string clip = Path.Combine(folder, "selftest.mp4");
            using (Stream resource = typeof(MediaEngine).Assembly.GetManifestResourceStream("TallyCaster.Media.Assets.selftest.mp4")
                ?? throw new InvalidOperationException("Self-test clip is missing."))
            using (FileStream file = File.Create(clip))
            {
                resource.CopyTo(file);
            }

            RegistrationResult registration = Register(clip);
            if (registration.Asset is not { } asset)
            {
                return new EngineStatus(EngineHealth.SelfTestFailed, registration.Error, NativeCode: registration.NativeCode, Runtime: runtime);
            }

            SelfTestEncode(asset, Path.Combine(folder, "selftest.flv"), cancellationToken);
            return new EngineStatus(EngineHealth.Ready, Runtime: runtime);
        }
        catch (MediaException ex)
        {
            return new EngineStatus(EngineHealth.SelfTestFailed, ex.Error, NativeCode: ex.NativeCode, Runtime: runtime);
        }
        catch (OutputException ex)
        {
            EngineHealth health = ex.Error == OutputError.EncoderUnavailable ? EngineHealth.EncoderUnavailable : EngineHealth.SelfTestFailed;
            return new EngineStatus(health, OutputError: ex.Error, NativeCode: ex.NativeCode, Runtime: runtime);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    internal static RegistrationResult Register(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new RegistrationResult(path ?? string.Empty, null, MediaError.FileNotFound);
        }

        string full;
        try
        {
            if (IsNetworkPath(path))
            {
                return new RegistrationResult(path, null, MediaError.NetworkPathNotSupported);
            }

            full = Path.GetFullPath(path);
            if (IsNetworkPath(full))
            {
                return new RegistrationResult(path, null, MediaError.NetworkPathNotSupported);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new RegistrationResult(path, null, MediaError.FileNotFound);
        }

        FileInfo info = new(full);
        if (!info.Exists)
        {
            return new RegistrationResult(full, null, MediaError.FileNotFound);
        }

        FileStamp stamp = new(info.Length, info.LastWriteTimeUtc);
        Mp4EditOffsets offsets;
        try
        {
            using FileStream stream = new(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            MediaError containerError = Mp4EditList.TryRead(stream, out offsets);
            if (containerError != MediaError.None)
            {
                return new RegistrationResult(full, null, containerError);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new RegistrationResult(full, null, MediaError.FileNotFound);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new RegistrationResult(full, null, MediaError.AccessDenied, ex.HResult);
        }

        NativeProbeInfo probe;
        int native;
        try
        {
            int started = EnsureMediaFoundation(out native);
            if (started != (int)NativeStatus.Ok)
            {
                return new RegistrationResult(full, null, MediaError.MediaFoundationUnavailable, native);
            }

            int status = NativeMethods.tcm_probe(full, out probe, out native);
            if (status != (int)NativeStatus.Ok)
            {
                return new RegistrationResult(full, null, NativeErrors.ToMediaError(status), native);
            }
        }
        catch (OutputException ex)
        {
            return new RegistrationResult(full, null, MediaError.Unknown, ex.NativeCode);
        }

        if (probe.Seekable == 0)
        {
            return new RegistrationResult(full, null, MediaError.NotSeekable);
        }

        StreamTiming timing = Mp4EditList.Reconcile(offsets, TimeSpan.FromTicks(probe.FirstVideoTime));
        bool sideways = probe.Rotation is 90 or 270;
        VideoTrackInfo video = new(
            sideways ? probe.Height : probe.Width,
            sideways ? probe.Width : probe.Height,
            probe.FrameRateDen > 0 ? (double)probe.FrameRateNum / probe.FrameRateDen : 0,
            "H.264",
            ProfileName(probe.H264Profile));
        AudioTrackInfo? audio = probe.HasAudio != 0
            ? new AudioTrackInfo(probe.AudioSampleRate, probe.AudioChannels, "AAC")
            : null;
        MediaAsset asset = new(Guid.NewGuid(), full, TimeSpan.FromTicks(probe.Duration), video, audio, stamp, timing);
        return new RegistrationResult(full, asset, MediaError.None);
    }

    internal static PreparedMedia Prepare(MediaAsset asset, TimeSpan inPoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (inPoint < TimeSpan.Zero)
        {
            throw new MediaException(MediaError.NoFrameAfterInPoint);
        }

        if (inPoint >= asset.Duration)
        {
            throw new MediaException(MediaError.InPointBeyondEnd);
        }

        VerifyUnchanged(asset);
        int started = EnsureMediaFoundation(out int native);
        if (started != (int)NativeStatus.Ok)
        {
            throw new MediaException(MediaError.MediaFoundationUnavailable, native);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ClipReader reader = ClipReader.Open(asset, withAudio: true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan effective = reader.Seek(inPoint);
            cancellationToken.ThrowIfCancellationRequested();
            return new PreparedMedia(reader, inPoint, effective);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>Throws when the file was removed or replaced since registration (design: 素材).</summary>
    internal static void VerifyUnchanged(MediaAsset asset)
    {
        FileInfo info = new(asset.Path);
        if (!info.Exists)
        {
            throw new MediaException(MediaError.FileNotFound);
        }

        if (info.Length != asset.Stamp.Length || info.LastWriteTimeUtc != asset.Stamp.LastWriteUtc)
        {
            throw new MediaException(MediaError.FileChanged);
        }
    }

    /// <summary>Starts Media Foundation once per process; later calls return the first result.</summary>
    internal static int EnsureMediaFoundation(out int native)
    {
        lock (StartupGate)
        {
            if (s_startupStatus == 1)
            {
                MediaRuntime.EnsureLoaded();
                int code;
                s_startupStatus = NativeMethods.tcm_mf_startup(out code);
                s_startupNative = code;
            }

            native = s_startupNative;
            return s_startupStatus;
        }
    }

    public static bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            path = path[4..];
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        if (path.Contains("://", StringComparison.Ordinal))
        {
            return true;
        }

        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':')
        {
            return false;
        }

        try
        {
            return new DriveInfo(root[..1]).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static string ProfileName(int profile) => profile switch
    {
        66 => "Baseline",
        77 => "Main",
        88 => "Extended",
        100 => "High",
        256 => "Constrained Baseline",
        257 => "Constrained High",
        _ => string.Empty,
    };

    private static void SelfTestEncode(MediaAsset asset, string flvPath, CancellationToken cancellationToken)
    {
        const int Frames = 15;
        using PreparedMedia prepared = Prepare(asset, TimeSpan.Zero, cancellationToken);
        using ClipReader reader = prepared.TakeReader();
        using Publisher publisher = Publisher.Create(PublisherOptions.ForFile(flvPath), OutputQuality.Default);
        publisher.Connect(cancellationToken);

        byte[] nv12 = new byte[NativeMethods.FrameBytes];
        short[] pcm = new short[NativeMethods.SamplesPerFrame * NativeMethods.Channels];
        long videoPackets = 0;
        long audioPackets = 0;
        for (int n = 0; n < Frames; n++)
        {
            TimeSpan position = prepared.EffectiveIn + PlayoutSession.FrameOffset(n);
            int status = reader.Pull(position, nv12, pcm, out _, out int native);
            if (status == (int)NativeStatus.Eof)
            {
                break;
            }

            if (status != (int)NativeStatus.Ok)
            {
                throw NativeErrors.MediaFailure(status, native);
            }

            status = publisher.Write(nv12, pcm, n, n == 0, out NativeWriteStats stats, out NativeError error);
            if (status != (int)NativeStatus.Ok)
            {
                throw NativeErrors.OutputFailure(error);
            }

            videoPackets += stats.VideoPackets;
            audioPackets += stats.AudioPackets;
        }

        if (publisher.Close(flush: true, out NativeError closeError) != (int)NativeStatus.Ok)
        {
            throw NativeErrors.OutputFailure(closeError);
        }

        // Video packets are counted when written; the flush in Close adds the rest. A short run that wrote
        // nothing at all means the encoders produced no output.
        if (audioPackets == 0 && videoPackets == 0 && new FileInfo(flvPath).Length < 1024)
        {
            throw new OutputException(OutputError.EncoderFailed, "selftest");
        }
    }
}
