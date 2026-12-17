using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.App.Services;
using TallyCaster.App.ViewModels;

namespace TallyCaster.Tests.Media;

/// <summary>Skips when the native bridge and FFmpeg runtime have not been built (eng\build-native.ps1, eng\media\build.ps1).</summary>
public sealed class NativeFactAttribute : FactAttribute
{
    public NativeFactAttribute()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "TallyCaster.MediaBridge.dll")))
        {
            Skip = "The native media bridge is not built.";
        }
    }
}

/// <summary>Runs the production media path on the embedded self-test clip (0.8 s, 320x180, 30 fps).</summary>
public sealed class MediaEngineIntegrationTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string _folder = Directory.CreateTempSubdirectory("tallycaster-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [NativeFact]
    public async Task CheckAsync_ReportsReady()
    {
        EngineStatus status = await new MediaEngine().CheckAsync();

        Assert.Equal(EngineHealth.Ready, status.Health);
        Assert.Contains("h264_mf", status.Runtime!.Encoders);
        Assert.Contains("aac_mf", status.Runtime.Encoders);
    }

    [NativeFact]
    public async Task RegisterAsync_DescribesTheClip()
    {
        RegistrationResult result = await new MediaEngine().RegisterAsync(CopyClip());

        Assert.Equal(MediaError.None, result.Error);
        MediaAsset asset = result.Asset!;
        Assert.Equal(320, asset.Video.Width);
        Assert.Equal(180, asset.Video.Height);
        Assert.Equal(30, asset.Video.FrameRate, precision: 1);
        Assert.InRange(asset.Duration.TotalSeconds, 0.75, 0.85);
        AudioTrackInfo audio = asset.Audio!.Value;
        Assert.Equal(48000, audio.SampleRate);
        Assert.Equal(2, audio.Channels);
    }

    [NativeFact]
    public async Task Thumbnails_ShareShortClipFrameAndRefreshAfterStartChanges()
    {
        var engine = new MediaEngine();
        var result = await engine.RegisterAsync(CopyClip());
        var pool = new MediaItemViewModel(result.Path);
        pool.Complete(result);
        var item = new PlaylistItem(new(result.Path, TimeSpan.Zero));
        var cache = new ThumbnailCache(path => engine.RegisterAsync(path));
        var first = await cache.GetAsync(pool.Thumbnail!);
        Assert.Equal((64, 36), (first.PixelWidth, first.PixelHeight));
        Assert.Same(first, await cache.GetAsync(item.Thumbnail));

        item.SetStart(TimeSpan.FromSeconds(0.4));
        var later = await cache.GetAsync(item.Thumbnail);
        var pixels = new byte[64 * 36 * 4];
        later.CopyPixels(pixels, 64 * 4, 0);
        Assert.NotSame(first, later);
        Assert.Contains(pixels, b => b is > 0 and < 255);
        Assert.Equal(0, engine.ProgramMonitor.Sequence);
    }

    [NativeFact]
    public async Task PrepareAsync_RejectsInPointsPastTheEndAndChangedFiles()
    {
        MediaEngine engine = new();
        string path = CopyClip();
        MediaAsset asset = (await engine.RegisterAsync(path)).Asset!;

        MediaException beyond = await Assert.ThrowsAsync<MediaException>(() => engine.PrepareAsync(asset, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(MediaError.InPointBeyondEnd, beyond.Error);

        File.AppendAllText(path, "x");
        MediaException changed = await Assert.ThrowsAsync<MediaException>(() => engine.PrepareAsync(asset, TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(MediaError.FileChanged, changed.Error);
    }

    [NativeFact]
    public async Task FileSession_SendsTheClipThenHoldsOnBlack()
    {
        MediaEngine engine = new();
        MediaAsset asset = (await engine.RegisterAsync(CopyClip())).Asset!;
        string flv = Path.Combine(_folder, "program.flv");
        List<ProgramEvent> events = [];

        await using (PlayoutSession session = engine.CreateFileSession(flv, OutputQuality.Default))
        {
            session.ProgramEvent += (_, e) => { lock (events) { events.Add(e); } };
            await session.ConnectAsync(CancellationToken.None);
            IPreparedMedia media = await engine.PrepareAsync(asset, TimeSpan.FromSeconds(0.5), CancellationToken.None);
            long generation = await session.TakeAsync(media, CancellationToken.None).WaitAsync(Timeout);

            await WaitUntil(() => session.Status.IsHolding);
            Assert.Equal(asset, session.LastSentPosition!.Asset);
            Assert.InRange(session.LastSentPosition.Position.TotalSeconds, 0.7, 0.8);
            Assert.True(engine.ProgramMonitor.Sequence > 0);
            lock (events)
            {
                Assert.Contains(events, e => e.Kind == ProgramEventKind.EndOfMedia && e.Generation == generation);
            }

            await session.StopAsync().WaitAsync(Timeout);
        }

        Assert.True(new FileInfo(flv).Length > 10_000);
    }

    [NativeFact]
    public async Task TakeAsync_BeforeConnectFails()
    {
        MediaEngine engine = new();
        MediaAsset asset = (await engine.RegisterAsync(CopyClip())).Asset!;
        await using PlayoutSession session = engine.CreateFileSession(Path.Combine(_folder, "p.flv"), OutputQuality.Default);
        IPreparedMedia media = await engine.PrepareAsync(asset, TimeSpan.Zero, CancellationToken.None);

        await Assert.ThrowsAnyAsync<Exception>(() => session.TakeAsync(media, CancellationToken.None));
    }

    [NativeFact]
    public async Task PreviewPlayer_ShowsTheCueFramePlaysToTheEndAndRestarts()
    {
        MediaEngine engine = new();
        MediaAsset asset = (await engine.RegisterAsync(CopyClip())).Asset!;
        using PreviewPlayer preview = engine.CreatePreview();

        preview.Open(asset, TimeSpan.FromSeconds(0.4));
        await WaitUntil(() => preview.State.Asset == asset && preview.Frames.Sequence > 0 &&
            preview.Position >= TimeSpan.FromSeconds(0.39));
        Assert.InRange(preview.Position.TotalSeconds, 0.39, 0.44);
        Assert.Equal(asset, preview.State.Asset);
        Assert.False(preview.State.IsPlaying);

        preview.Play();
        await WaitUntil(() => preview.State.IsAtEnd);
        Assert.False(preview.State.IsPlaying);
        Assert.InRange(preview.Position.TotalSeconds, 0.7, 0.8);

        preview.Play();
        await WaitUntil(() => preview.State.IsPlaying || preview.Position < TimeSpan.FromSeconds(0.5));
        preview.Pause();
        preview.Seek(TimeSpan.FromSeconds(0.2));
        await WaitUntil(() => !preview.State.IsPlaying && Math.Abs(preview.Position.TotalSeconds - 0.2) < 0.04);

        preview.Close();
        await WaitUntil(() => preview.State.Asset is null);
    }

    private string CopyClip()
    {
        string path = Path.Combine(_folder, $"clip-{Guid.NewGuid():N}.mp4");
        using Stream resource = typeof(MediaEngine).Assembly.GetManifestResourceStream("TallyCaster.Media.Assets.selftest.mp4")!;
        using FileStream file = File.Create(path);
        resource.CopyTo(file);
        return path;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the media path.");
            await Task.Delay(20);
        }
    }
}
