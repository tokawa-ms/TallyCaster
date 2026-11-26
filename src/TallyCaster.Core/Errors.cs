namespace TallyCaster.Core;

/// <summary>Reasons a clip cannot be registered, prepared or read. Messages are built by the UI.</summary>
public enum MediaError
{
    None,
    FileNotFound,
    AccessDenied,
    FileChanged,
    NetworkPathNotSupported,
    UnsupportedContainer,
    NoVideo,
    UnsupportedVideoCodec,
    UnsupportedVideoFormat,
    UnsupportedAudioCodec,
    HdrNotSupported,
    ProtectedContent,
    MultipleEdits,
    NotSeekable,
    NoFrameAfterInPoint,
    InPointBeyondEnd,
    DecodeFailed,
    ReadFailed,
    MediaFoundationUnavailable,
    Unknown,
}

/// <summary>Reasons the output (encoders, FLV, RTMP(S)) failed. Never carries the URL or key.</summary>
public enum OutputError
{
    None,
    RuntimeUnavailable,
    EncoderUnavailable,
    EncoderFailed,
    AudioConfigMismatch,
    HostNotFound,
    ConnectFailed,
    TlsFailed,
    PublishRejected,
    TimedOut,
    WriteFailed,
    Cancelled,
    Unknown,
}

public sealed class MediaException(MediaError error, int nativeCode = 0)
    : Exception($"Media error {error} (code {nativeCode})")
{
    public MediaError Error { get; } = error;

    public int NativeCode { get; } = nativeCode;
}

/// <summary>Output failure. <paramref name="stage"/> names the step, e.g. "connect" or "write".</summary>
public sealed class OutputException(OutputError error, string stage, int nativeCode = 0)
    : Exception($"Output error {error} at {stage} (code {nativeCode})")
{
    public OutputError Error { get; } = error;

    public string Stage { get; } = stage;

    public int NativeCode { get; } = nativeCode;
}
