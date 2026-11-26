using TallyCaster.Core;

namespace TallyCaster.Tests.Core;

public sealed class IngestTargetTests
{
    [Theory]
    [InlineData("rtmps://ingest.example.test/live/")]
    [InlineData("rtmps://ingest.example.test:50119/live/app")]
    [InlineData("rtmps://ingest.example.test/live?token=abc")]
    [InlineData("  rtmps://ingest.example.test/live  ")]
    public void TryCreate_AcceptsRtmpsUrls(string url)
    {
        Assert.Equal(IngestTargetError.None, IngestTarget.TryCreate(url, "key-123", out var target));
        Assert.False(target!.IsPlaintext);
        Assert.Equal("ingest.example.test", target.Host);
        Assert.Equal("key-123", target.StreamKey);
    }

    [Fact]
    public void TryCreate_MarksPlainRtmpForConfirmation()
    {
        Assert.Equal(IngestTargetError.None, IngestTarget.TryCreate("rtmp://ingest.example.test:1935/live", "k", out var target));
        Assert.True(target!.IsPlaintext);
    }

    [Theory]
    [InlineData("", "k", IngestTargetError.ServerUrlEmpty)]
    [InlineData("srt://ingest.example.test:9000", "k", IngestTargetError.UnsupportedScheme)]
    [InlineData("https://ingest.example.test/live", "k", IngestTargetError.UnsupportedScheme)]
    [InlineData("ingest.example.test/live", "k", IngestTargetError.ServerUrlInvalid)]
    [InlineData("rtmps://user:pass@ingest.example.test/live", "k", IngestTargetError.UserInfoNotAllowed)]
    [InlineData("rtmps://ingest.example.test/live#x", "k", IngestTargetError.FragmentNotAllowed)]
    [InlineData("rtmps://ingest.example.test/li\nve", "k", IngestTargetError.LineBreakNotAllowed)]
    [InlineData("rtmps://ingest.example.test/li ve", "k", IngestTargetError.ServerUrlInvalid)]
    [InlineData("rtmps://ingest.example.test/live", "", IngestTargetError.StreamKeyEmpty)]
    [InlineData("rtmps://ingest.example.test/live", "   ", IngestTargetError.StreamKeyEmpty)]
    [InlineData("rtmps://ingest.example.test/live", "a\r\nb", IngestTargetError.LineBreakNotAllowed)]
    [InlineData("rtmps://ingest.example.test/live", "a b", IngestTargetError.StreamKeyInvalid)]
    public void TryCreate_RejectsInvalidInput(string url, string key, IngestTargetError expected)
    {
        Assert.Equal(expected, IngestTarget.TryCreate(url, key, out var target));
        Assert.Null(target);
    }

    [Fact]
    public void ToString_ShowsOnlySchemeAndHost()
    {
        IngestTarget.TryCreate("rtmps://ingest.example.test:50119/secret-path?q=secret-query", "secret-key", out var target);

        var text = target!.ToString();

        Assert.Equal("rtmps://ingest.example.test", text);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }
}
