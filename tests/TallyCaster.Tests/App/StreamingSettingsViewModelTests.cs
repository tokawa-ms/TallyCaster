using System.Windows.Media;
using System.Windows.Media.Imaging;
using TallyCaster.App.Localization;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

/// <summary>TEST-014: the Streaming settings tab, through the main view model as the window uses it.</summary>
public sealed class StreamingSettingsViewModelTests
{
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(5));

    [Theory]
    [InlineData(".bmp")]
    [InlineData(".jpg")]
    [InlineData(".png")]
    public async Task ConfiguredStill_IsPreloadedLetterboxedAndRetainedAcrossAutomaticTakes(string extension)
    {
        await using var app = new AppHarness();
        string folder = Directory.CreateDirectory(Path.GetDirectoryName(app.Store.FilePath)!).FullName;
        string path = Path.Combine(folder, "cover" + extension);
        var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null,
            new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255 }, 6);
        BitmapEncoder encoder = extension switch
        {
            ".jpg" => new JpegBitmapEncoder(),
            ".png" => new PngBitmapEncoder(),
            _ => new BmpBitmapEncoder(),
        };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(path)) encoder.Save(file);
        app.Prompt.Files.Add(path);
        app.Settings.SelectStillCommand.Execute(null);
        Assert.Null(app.Settings.StillErrorText);
        app.Settings.SelectedVideo = app.Settings.VideoChoices[0];
        app.Store.Load(out string? saved);
        Assert.Equal(path, saved);
        var restored = new StreamingSettingsViewModel(app.Controller, app.Store, app.Prompt, saved);
        Assert.NotNull(restored.Still);
        File.Delete(path);
        app.Settings.SelectStillCommand.Execute(null);
        Assert.NotNull(app.Settings.StillErrorText);

        var program = app.Main.Program;
        Assert.False(program.StillCommand.CanExecute(null));
        await app.GoLiveAsync(_a);
        await app.Main.Playlist.EnqueueAsync(TestAssets.Create("B", TimeSpan.FromSeconds(30)), TimeSpan.Zero);
        program.FadeCommand.Execute(null);
        program.StillCommand.Execute(null);
        var session = Assert.Single(app.Engine.Sessions);
        ProgramStill still = Assert.IsType<ProgramStill>(session.Emergency.Still);
        Assert.Equal(16, still.Pixels.Span[279]);
        Assert.InRange(still.Pixels.Span[280], (byte)61, (byte)64);
        Assert.False(program.FadeCommand.CanExecute(null));
        session.Raise(ProgramEventKind.EndOfMedia);
        await TestAssets.Eventually(() => app.Main.Playlist.IsEmpty);
        Assert.Same(still, session.Emergency.Still);
        program.StillCommand.Execute(null);
        Assert.Null(session.Emergency.Still);
        Assert.True(session.Emergency.FadeToBlack);
        program.FadeCommand.Execute(null);
        Assert.Equal(EmergencyOutput.Normal, session.Emergency);
    }

    [Fact]
    public async Task Choices_ListReq009ValuesAndMarkTheDefaults()
    {
        using var culture = CultureScope.Use("en-US");
        await using var app = new AppHarness();

        Assert.Equal(OutputQuality.VideoChoices, app.Settings.VideoChoices.Select(c => c.Kbps));
        Assert.Equal(OutputQuality.AudioChoices, app.Settings.AudioChoices.Select(c => c.Kbps));
        Assert.Equal([2000], app.Settings.VideoChoices.Where(c => c.IsDefault).Select(c => c.Kbps));
        Assert.Equal([128], app.Settings.AudioChoices.Where(c => c.IsDefault).Select(c => c.Kbps));
        Assert.Equal(new OutputQuality(2000, 128), app.Settings.Quality);
        Assert.Equal("2,000 kbps (default)", app.Settings.SelectedVideo.Label);
        Assert.Contains(UiText.Kbps(4256), app.Settings.UplinkText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Apply_WithAnInvalidUrl_ShowsTheReasonAndClearsTheTarget()
    {
        await using var app = new AppHarness();
        app.Apply();
        Assert.True(app.Controller.Snapshot.HasTarget);

        app.Apply(url: "https://ingest.example.test/live");

        Assert.Equal(UiText.Describe(IngestTargetError.UnsupportedScheme), app.Settings.ErrorText);
        Assert.False(app.Settings.IsApplied);
        Assert.False(app.Controller.Snapshot.HasTarget);
        Assert.Equal(UiText.Get("Status_NoTarget"), app.Main.StatusDetail);
    }

    [Fact]
    public async Task Apply_UpdatesTheStatusBarImmediately()
    {
        await using var app = new AppHarness();
        Assert.Equal(UiText.Get("Status_NoTarget"), app.Main.StatusDetail);

        app.Apply();

        Assert.Equal(UiText.Format("Status_ReadyToSend", "rtmps://ingest.example.test"), app.Main.StatusDetail);
        Assert.Equal(UiText.Format("Settings_Applied", "rtmps://ingest.example.test"), app.Settings.AppliedText);
        Assert.False(app.Settings.IsEdited);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apply_PlainRtmp_AsksFirst(bool answer)
    {
        await using var app = new AppHarness();
        app.Prompt.Answers.Enqueue(answer);

        app.Apply(url: "rtmp://127.0.0.1:1935/live");

        Assert.Equal([UiText.Format("Confirm_Plaintext", "rtmp://127.0.0.1")], app.Prompt.Questions);
        Assert.Equal(answer, app.Settings.IsApplied);
        Assert.Equal(answer, app.Settings.IsPlaintextApplied);
        Assert.Equal(answer, app.Controller.Snapshot.HasTarget);
    }

    [Fact]
    public async Task EditingAfterApply_IsFlaggedUntilAppliedAgain()
    {
        await using var app = new AppHarness();
        app.Apply();

        app.Settings.SetStreamKey("other-key");
        Assert.True(app.Settings.IsEdited);

        app.Settings.ApplyCommand.Execute(null);
        Assert.False(app.Settings.IsEdited);
    }

    [Fact]
    public async Task QualityChange_IsSavedWithoutTheDestination()
    {
        await using var app = new AppHarness();
        app.Apply(key: "secret-stream-key");

        app.Settings.SelectedVideo = app.Settings.VideoChoices.Single(c => c.Kbps == 3000);
        app.Settings.SelectedAudio = app.Settings.AudioChoices.Single(c => c.Kbps == 192);

        Assert.Equal(new OutputQuality(3000, 192), app.Store.Load());
        string json = File.ReadAllText(app.Store.FilePath);
        Assert.DoesNotContain("secret-stream-key", json, StringComparison.Ordinal);
        Assert.DoesNotContain("example", json, StringComparison.Ordinal);
        Assert.Null(app.Settings.SaveErrorText);
        Assert.Contains(UiText.Kbps(6384), app.Settings.UplinkText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task QualityChange_IsUsedByTheNextSession()
    {
        await using var app = new AppHarness();
        app.Settings.SelectedVideo = app.Settings.VideoChoices.Single(c => c.Kbps == 1000);
        app.Settings.SelectedAudio = app.Settings.AudioChoices.Single(c => c.Kbps == 96);

        await app.GoLiveAsync(_a);

        Assert.Equal(new OutputQuality(1000, 96), Assert.Single(app.Engine.Sessions).Quality);
    }

    [Fact]
    public async Task WhileConnecting_SettingsAreLockedAndChangesRevert()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        await app.Main.Playlist.EnqueueAsync(_a, TimeSpan.Zero);
        var gate = new TaskCompletionSource();
        app.Engine.OnCreateSession = s => s.ConnectGate = gate;

        Task<TakeResult> take = app.Controller.TakeAsync();
        await TestAssets.Eventually(() => app.Main.State == ProgramState.Connecting);

        Assert.False(app.Settings.CanEdit);
        Assert.False(app.Settings.ApplyCommand.CanExecute(null));
        Assert.Equal(UiText.Get("Settings_Locked"), app.Settings.LockedText);
        app.Settings.SelectedVideo = app.Settings.VideoChoices.Single(c => c.Kbps == 500);
        Assert.Equal(OutputQuality.Default, app.Settings.Quality);
        Assert.Equal(OutputQuality.Default, app.Controller.Snapshot.Quality);
        Assert.False(File.Exists(app.Store.FilePath));

        gate.SetResult();
        Assert.Equal(TakeResult.Taken, await take);
        await TestAssets.Eventually(() => app.Main.State == ProgramState.Live);
        Assert.False(app.Settings.CanEdit);
    }
}
