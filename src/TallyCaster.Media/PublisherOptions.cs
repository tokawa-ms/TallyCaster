using TallyCaster.Core;

namespace TallyCaster.Media;

/// <summary>
/// What the FLV publisher connects to. For RTMP(S) the app, publish name and tcUrl are given explicitly so
/// FFmpeg does not guess them from the URL: the server URL's path, port and query are kept as typed, and the
/// stream key is passed verbatim as the publish name, never appended to the query or re-escaped.
/// Built just before connecting and never logged (SEC-001).
/// </summary>
internal sealed record PublisherOptions(string Url, string? App, string? PlayPath, string? TcUrl)
{
    public static PublisherOptions Build(IngestTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        // OriginalString keeps the user's escaping and case; IngestTarget has already rejected user info,
        // fragments, whitespace and other schemes.
        string original = target.ServerUrl.OriginalString;
        int schemeEnd = original.IndexOf("://", StringComparison.Ordinal);
        string rest = original[(schemeEnd + 3)..];
        int authorityEnd = rest.IndexOfAny(['/', '?']);
        string authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        string pathAndQuery = authorityEnd < 0 ? string.Empty : rest[authorityEnd..];

        int queryStart = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        string path = queryStart < 0 ? pathAndQuery : pathAndQuery[..queryStart];
        string query = queryStart < 0 ? string.Empty : pathAndQuery[queryStart..];

        string app = path.Trim('/') + query;
        string tcUrl = $"{target.ServerUrl.Scheme}://{authority}/{app}";
        return new PublisherOptions(tcUrl, app, target.StreamKey, tcUrl);
    }

    /// <summary>Writes the program to a local FLV file instead of a server (probes and self-test).</summary>
    public static PublisherOptions ForFile(string path) => new(path, null, null, null);

    public bool IsNetwork => App is not null;

    // Records print every member; this one holds the key.
    public override string ToString() => IsNetwork ? "PublisherOptions { network }" : "PublisherOptions { file }";
}
