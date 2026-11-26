namespace TallyCaster.Core;

public enum IngestTargetError
{
    None,
    ServerUrlEmpty,
    ServerUrlInvalid,
    UnsupportedScheme,
    MissingHost,
    UserInfoNotAllowed,
    FragmentNotAllowed,
    LineBreakNotAllowed,
    StreamKeyEmpty,
    StreamKeyInvalid,
}

/// <summary>
/// The Teams server ingest URL and stream key, held only in memory (SEC-001).
/// <see cref="ToString"/> never includes the path, query or key.
/// </summary>
public sealed class IngestTarget
{
    private IngestTarget(Uri serverUrl, string streamKey)
    {
        ServerUrl = serverUrl;
        StreamKey = streamKey;
    }

    public Uri ServerUrl { get; }

    public string StreamKey { get; }

    /// <summary><c>true</c> for plain <c>rtmp</c>, which requires a warning and explicit confirmation.</summary>
    public bool IsPlaintext => ServerUrl.Scheme == "rtmp";

    /// <summary>The only part of the destination that may appear in logs.</summary>
    public string Host => ServerUrl.IdnHost;

    public static IngestTargetError TryCreate(string? serverUrl, string? streamKey, out IngestTarget? target)
    {
        target = null;
        var url = serverUrl?.Trim();
        var key = streamKey?.Trim();

        if (string.IsNullOrEmpty(url))
        {
            return IngestTargetError.ServerUrlEmpty;
        }

        if (url.AsSpan().ContainsAny('\r', '\n'))
        {
            return IngestTargetError.LineBreakNotAllowed;
        }

        if (url.Any(char.IsControl) || url.Any(char.IsWhiteSpace))
        {
            return IngestTargetError.ServerUrlInvalid;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return IngestTargetError.ServerUrlInvalid;
        }

        if (uri.Scheme is not ("rtmps" or "rtmp"))
        {
            return IngestTargetError.UnsupportedScheme;
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            return IngestTargetError.MissingHost;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return IngestTargetError.UserInfoNotAllowed;
        }

        if (url.Contains('#'))
        {
            return IngestTargetError.FragmentNotAllowed;
        }

        if (string.IsNullOrEmpty(key))
        {
            return IngestTargetError.StreamKeyEmpty;
        }

        if (key.AsSpan().ContainsAny('\r', '\n'))
        {
            return IngestTargetError.LineBreakNotAllowed;
        }

        if (key.Any(char.IsControl) || key.Any(char.IsWhiteSpace))
        {
            return IngestTargetError.StreamKeyInvalid;
        }

        target = new IngestTarget(uri, key);
        return IngestTargetError.None;
    }

    public override string ToString() => $"{ServerUrl.Scheme}://{Host}";
}
