using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.Tests.Media;

public sealed class PublisherOptionsTests
{
    [Theory]
    [InlineData("rtmps://ingest.example.test/live/", "rtmps://ingest.example.test/live", "live")]
    [InlineData("rtmps://ingest.example.test:50119/live/app", "rtmps://ingest.example.test:50119/live/app", "live/app")]
    [InlineData("rtmps://ingest.example.test/live?token=a%2Fb&x=1", "rtmps://ingest.example.test/live?token=a%2Fb&x=1", "live?token=a%2Fb&x=1")]
    [InlineData("rtmp://ingest.example.test:1935/", "rtmp://ingest.example.test:1935/", "")]
    [InlineData("rtmps://Ingest.Example.Test/Live/A%20B", "rtmps://Ingest.Example.Test/Live/A%20B", "Live/A%20B")]
    public void Build_KeepsServerPathAndQueryAsTheApp(string url, string tcUrl, string app)
    {
        PublisherOptions options = Build(url, "key");

        Assert.Equal(tcUrl, options.Url);
        Assert.Equal(tcUrl, options.TcUrl);
        Assert.Equal(app, options.App);
        Assert.True(options.IsNetwork);
    }

    [Theory]
    [InlineData("key-123")]
    [InlineData("a/b?c=d&e%2F")]
    [InlineData("日本語キー")]
    public void Build_PassesTheStreamKeyVerbatimAsThePublishName(string key)
    {
        PublisherOptions options = Build("rtmps://ingest.example.test/live", key);

        Assert.Equal(key, options.PlayPath);
        Assert.DoesNotContain(key, options.Url, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_HidesKeyPathAndQuery()
    {
        PublisherOptions options = Build("rtmps://ingest.example.test/secret-path?q=secret-query", "secret-key");

        Assert.DoesNotContain("secret", options.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ingest", options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ForFile_IsNotNetwork()
    {
        PublisherOptions options = PublisherOptions.ForFile(@"C:\temp\out.flv");

        Assert.False(options.IsNetwork);
        Assert.Null(options.PlayPath);
        Assert.Equal(@"C:\temp\out.flv", options.Url);
    }

    private static PublisherOptions Build(string url, string key)
    {
        Assert.Equal(IngestTargetError.None, IngestTarget.TryCreate(url, key, out IngestTarget? target));
        return PublisherOptions.Build(target!);
    }
}
