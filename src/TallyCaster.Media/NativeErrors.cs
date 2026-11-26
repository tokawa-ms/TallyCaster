using TallyCaster.Core;
using TallyCaster.Media.Interop;

namespace TallyCaster.Media;

/// <summary>Maps bridge status codes to the Core error enums. Native code never returns text (SEC-001).</summary>
internal static class NativeErrors
{
    public static MediaError ToMediaError(int status) => (NativeStatus)status switch
    {
        NativeStatus.MediaFoundationUnavailable => MediaError.MediaFoundationUnavailable,
        NativeStatus.FileNotFound => MediaError.FileNotFound,
        NativeStatus.AccessDenied => MediaError.AccessDenied,
        NativeStatus.UnsupportedContainer => MediaError.UnsupportedContainer,
        NativeStatus.NoVideo => MediaError.NoVideo,
        NativeStatus.UnsupportedVideoCodec => MediaError.UnsupportedVideoCodec,
        NativeStatus.UnsupportedVideoFormat => MediaError.UnsupportedVideoFormat,
        NativeStatus.UnsupportedAudioCodec => MediaError.UnsupportedAudioCodec,
        NativeStatus.Hdr => MediaError.HdrNotSupported,
        NativeStatus.Protected => MediaError.ProtectedContent,
        NativeStatus.NotSeekable => MediaError.NotSeekable,
        NativeStatus.NoFrameAfterIn or NativeStatus.Eof => MediaError.NoFrameAfterInPoint,
        NativeStatus.DecodeFailed => MediaError.DecodeFailed,
        NativeStatus.ReadFailed => MediaError.ReadFailed,
        _ => MediaError.Unknown,
    };

    public static OutputError ToOutputError(int status) => (NativeStatus)status switch
    {
        NativeStatus.Runtime => OutputError.RuntimeUnavailable,
        NativeStatus.EncoderUnavailable => OutputError.EncoderUnavailable,
        NativeStatus.EncoderFailed => OutputError.EncoderFailed,
        NativeStatus.AudioConfig => OutputError.AudioConfigMismatch,
        NativeStatus.HostNotFound => OutputError.HostNotFound,
        NativeStatus.Connect => OutputError.ConnectFailed,
        NativeStatus.Tls => OutputError.TlsFailed,
        NativeStatus.PublishRejected => OutputError.PublishRejected,
        NativeStatus.Timeout => OutputError.TimedOut,
        NativeStatus.Write => OutputError.WriteFailed,
        NativeStatus.Cancelled => OutputError.Cancelled,
        _ => OutputError.Unknown,
    };

    public static string StageName(int stage) => (NativeStage)stage switch
    {
        NativeStage.Encoder => "encoder",
        NativeStage.Resolve => "resolve",
        NativeStage.Connect => "connect",
        NativeStage.Header => "header",
        NativeStage.Write => "write",
        NativeStage.Close => "close",
        _ => "unknown",
    };

    public static MediaException MediaFailure(int status, int native) => new(ToMediaError(status), native);

    public static OutputException OutputFailure(in NativeError error) =>
        new(ToOutputError(error.Status), StageName(error.Stage), error.Native);
}
