using TallyCaster.App.Localization;
using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.App.ViewModels;
using TallyCaster.App.Services;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

/// <summary>The main window's confirmations (REQ-003, REQ-007), status bar and startup check (CON-004).</summary>
public sealed class MainViewModelTests
{
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(5));
    private readonly MediaAsset _b = TestAssets.Create("B", TimeSpan.FromMinutes(5));

    [Fact]
    public async Task MediaPool_RestoresLastChangesAndKeepsMissingFiles()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        await app.Main.Pool.AddAsync([_a.Path, _b.Path]);
        app.Main.Pool.SelectedItem = app.Main.Pool.Items[0];
        app.Main.Pool.RemoveCommand.Execute(null);
        await app.Main.DisposeAsync();

        var controller = new PlayoutController(new FakeEngine(), app.Store.Load());
        var media = new MediaServices(_ => Task.FromResult(new EngineStatus(EngineHealth.Ready)),
            path => Task.FromResult(new RegistrationResult(path, null, MediaError.FileNotFound)), null, null);
        await using var restored = new MainViewModel(controller, app.Store, app.Prompt, InlineDispatcher.Instance, media);
        await restored.InitializeAsync();
        var item = Assert.Single(restored.Pool.Items);
        Assert.Equal(_b.Path, item.Path);
        Assert.False(item.IsAvailable);
        Assert.Equal([_b.Path], new MediaPoolStore(Path.Combine(Path.GetDirectoryName(app.Store.FilePath)!, "media-pool.json")).Load());
    }

    [Fact]
    public async Task MediaPool_InvalidSavedDataIsReportedAndNotOverwrittenOnStartup()
    {
        await using var app = new AppHarness();
        string path = Path.Combine(Path.GetDirectoryName(app.Store.FilePath)!, "media-pool.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{");
        await app.Main.InitializeAsync();
        Assert.Equal(UiText.Get("Pool_LoadError"), app.Main.Pool.PersistenceError);
        await app.Main.Pool.AddAsync([]);
        Assert.Equal("{", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task MediaPool_SaveFailureIsVisible()
    {
        await using var app = new AppHarness();
        string path = Path.Combine(Path.GetDirectoryName(app.Store.FilePath)!, "media-pool.json");
        Directory.CreateDirectory(path);
        await app.Main.Pool.AddAsync([_a.Path]);
        Assert.Equal(UiText.Get("Pool_SaveError"), app.Main.Pool.PersistenceError);
        Assert.Single(app.Main.Pool.Items);
    }

    [Fact]
    public async Task ShowFile_RestoresBothListsAndExactDuplicateCuePointsWithoutSavingDestination()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        string folder = Path.GetDirectoryName(app.Store.FilePath)!;
        app.Prompt.ShowPath = Path.Combine(folder, "番組.json");
        var pool = app.Main.Pool;
        var queue = app.Main.Playlist;
        await pool.AddAsync([_b.Path, _a.Path]);
        TimeSpan start = TimeSpan.FromTicks(12345678);
        await queue.EnqueueAsync(_a, start);
        await queue.EnqueueAsync(_a, TimeSpan.FromSeconds(3));
        await app.Main.SaveShowCommand.ExecuteAsync();
        string json = await File.ReadAllTextAsync(app.Prompt.ShowPath);
        Assert.DoesNotContain("ingest.example.test", json);
        Assert.DoesNotContain("dummy-key", json);

        pool.RemoveCommand.Execute(null);
        await queue.EnqueueAsync(_b, TimeSpan.Zero, atFront: true);
        app.Prompt.Answers.Enqueue(false);
        await app.Main.LoadShowCommand.ExecuteAsync();
        Assert.Single(pool.Items);
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);

        await app.Main.LoadShowCommand.ExecuteAsync();
        Assert.Null(app.Prompt.Error);
        Assert.Equal([_b.Path, _a.Path], pool.Items.Select(i => i.Path));
        Assert.All(pool.Items, i => Assert.True(i.IsAvailable));
        PlaylistEntry[] expected = [new(_a.Path, start), new(_a.Path, TimeSpan.FromSeconds(3))];
        Assert.Equal(expected, queue.Items.Select(i => i.Entry));
        Assert.Equal(expected, new PlaylistStore(Path.Combine(folder, "playlist.json")).Load());
        Assert.Equal(start, app.Controller.Snapshot.Cue.RequestedIn);
        Assert.Equal(_a.Name, app.Main.Cue.ClipName);
        Assert.Empty(app.Engine.Sessions);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"version":2,"mediaPool":[],"playlist":[]}""")]
    [InlineData("""{"version":1,"mediaPool":["relative.mp4"],"playlist":[]}""")]
    [InlineData("""{"version":1,"mediaPool":[],"playlist":[{"path":"C:\\a.mp4"}]}""")]
    [InlineData("""{"version":1,"mediaPool":[],"playlist":[{"path":"C:\\a.mp4","inPoint":"-00:00:01"}]}""")]
    public async Task ShowFile_InvalidDataDoesNotReplaceEitherList(string json)
    {
        await using var app = new AppHarness();
        await app.Main.Pool.AddAsync([_a.Path]);
        await app.Main.Playlist.EnqueueAsync(_b, TimeSpan.Zero);
        var cue = app.Controller.Snapshot.Cue;
        app.Prompt.ShowPath = Path.ChangeExtension(app.Store.FilePath, "show.json");
        await File.WriteAllTextAsync(app.Prompt.ShowPath, json);
        await app.Main.LoadShowCommand.ExecuteAsync();
        Assert.Equal(UiText.Get("Show_LoadError"), app.Prompt.Error);
        Assert.Equal(_a.Path, Assert.Single(app.Main.Pool.Items).Path);
        Assert.Equal(_b.Path, Assert.Single(app.Main.Playlist.Items).Entry.Path);
        Assert.Equal(cue, app.Controller.Snapshot.Cue);
    }

    [Fact]
    public async Task ShowFile_LoadIsBlockedWhileLiveAndEmptyShowClearsCueAfterStop()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        await app.Main.Playlist.EnqueueAsync(_b, TimeSpan.Zero);
        app.Prompt.ShowPath = Path.ChangeExtension(app.Store.FilePath, "show.json");
        await new ShowFile(ShowFile.CurrentVersion, [], []).SaveAsync(app.Prompt.ShowPath);
        Assert.False(app.Main.LoadShowCommand.CanExecute(null));
        await app.Main.LoadShowCommand.ExecuteAsync();
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        await app.Main.StopAsync();
        await app.Main.LoadShowCommand.ExecuteAsync();
        Assert.True(app.Main.Playlist.IsEmpty);
        Assert.False(app.Main.Cue.HasCue);
        Assert.False(app.Main.Cue.TakeCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailedStartupCheck_ExplainsAndBlocksTake()
    {
        await using var app = new AppHarness(_ => Task.FromResult(new EngineStatus(EngineHealth.EncoderUnavailable)));
        await app.Main.InitializeAsync();
        app.Apply();
        await app.Main.Playlist.EnqueueAsync(_a, TimeSpan.Zero);

        Assert.True(app.Controller.Snapshot.CanTake);
        Assert.False(app.Main.IsEngineReady);
        Assert.Equal(UiText.Format("Engine_Blocked", UiText.Describe(EngineHealth.EncoderUnavailable)), app.Main.EngineText);
        Assert.False(app.Main.Cue.TakeCommand.CanExecute(null));
    }

    [Fact]
    public async Task StartupCheckThatThrows_CountsAsFailed()
    {
        await using var app = new AppHarness(_ => throw new DllNotFoundException("tallycaster_native"));

        await app.Main.InitializeAsync();

        Assert.False(app.Main.IsEngineReady);
        Assert.Equal(UiText.Format("Engine_Blocked", UiText.Describe(EngineHealth.SelfTestFailed)), app.Main.EngineText);
    }

    [Fact]
    public async Task AddingFromPool_CuesFirstClipAndAppendsWithoutReplacingIt()
    {
        await using var app = new AppHarness();

        var pool = app.Main.Pool;
        await pool.AddAsync([_a.Path, _b.Path]);
        pool.EnqueueCommand.Execute(null);
        pool.Enqueue(pool.Items[1]);

        Assert.Empty(app.Prompt.Questions);
        Assert.Equal(["A.mp4", "B.mp4"], app.Main.Playlist.Items.Select(item => item.Name));
        Assert.Equal("A.mp4", app.Main.Cue.ClipName);
        Assert.Single(app.Engine.Prepared);
        Assert.Empty(app.Engine.Sessions);
    }

    [Fact]
    public async Task StatusBar_FollowsTheProgram()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);

        Assert.True(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_Live", "rtmps://ingest.example.test"), app.Main.StatusDetail);

        app.Engine.Sessions[0].Raise(ProgramEventKind.EndOfMedia);

        Assert.True(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_HoldingEnd", "A.mp4"), app.Main.StatusDetail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_AsksFirst(bool answer)
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        app.Prompt.Answers.Enqueue(answer);

        await app.Main.StopCommand.ExecuteAsync();

        Assert.Equal([UiText.Get("Confirm_Stop")], app.Prompt.Questions);
        Assert.Equal(answer ? ProgramState.Idle : ProgramState.Live, app.Main.State);
        Assert.Equal(answer ? 1 : 0, app.Engine.Sessions[0].StopCalls);
    }

    [Fact]
    public async Task Close_AsksOnlyWhileSending()
    {
        await using var app = new AppHarness();
        Assert.True(app.Main.ConfirmClose());
        Assert.Empty(app.Prompt.Questions);

        await app.GoLiveAsync(_a);
        app.Prompt.Answers.Enqueue(false);

        Assert.False(app.Main.ConfirmClose());
        Assert.Equal([UiText.Get("Confirm_ExitWhileLive")], app.Prompt.Questions);
    }

    [Fact]
    public async Task AfterAFault_OffersToCueTheLastSentPosition()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        await app.Main.Playlist.EnqueueAsync(_b, TimeSpan.Zero);
        var session = app.Engine.Sessions[0];
        session.LastSentPosition = new ProgramPosition(_a, TimeSpan.FromSeconds(161));

        session.Raise(ProgramEventKind.Faulted, outputError: OutputError.TimedOut);

        Assert.False(app.Main.IsOnAir);
        Assert.Equal(UiText.Format("Status_Faulted", UiText.Describe(OutputError.TimedOut)), app.Main.StatusDetail);
        Assert.Equal(UiText.Format("Status_Recovery", "A.mp4", "2:41"), app.Main.RecoveryText);

        await app.Main.CueRecoveryCommand.ExecuteAsync();

        Assert.Equal(_a, app.Controller.Snapshot.Cue.Asset);
        Assert.Equal(TimeSpan.FromSeconds(161), app.Controller.Snapshot.Cue.RequestedIn);
        Assert.Equal([_a.Name, _b.Name], app.Main.Playlist.Items.Select(i => i.Name));
    }
}
