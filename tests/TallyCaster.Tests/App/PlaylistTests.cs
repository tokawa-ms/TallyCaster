using TallyCaster.App.Localization;
using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

public sealed class PlaylistTests
{
    private readonly MediaAsset _a = TestAssets.Create("A", TimeSpan.FromMinutes(1));
    private readonly MediaAsset _b = TestAssets.Create("B", TimeSpan.FromMinutes(1));
    private readonly MediaAsset _c = TestAssets.Create("C", TimeSpan.FromMinutes(1));

    private static PlaylistStore Store(AppHarness app) =>
        new(Path.Combine(Path.GetDirectoryName(app.Store.FilePath)!, "playlist.json"));

    [Fact]
    public async Task Durations_TrackRestoredEntriesAndStartEdits()
    {
        await using var app = new AppHarness(savedQueue:
            [new(_a.Path, TimeSpan.FromSeconds(5)), new(_b.Path, TimeSpan.FromSeconds(10))]);
        await app.Main.InitializeAsync();
        var queue = app.Main.Playlist;
        Assert.Equal(["0:55.000", "0:50.000"], queue.Items.Select(i => i.DurationText));
        Assert.Equal(UiText.Format("Playlist_Total", "1:45.000"), queue.QueueDurationText);
        app.Prompt.OnEditStart = _ => TimeSpan.FromSeconds(20);
        await queue.EditStartAsync(queue.Items[1]);
        Assert.Equal("0:40.000", queue.Items[1].DurationText);
        Assert.Equal(UiText.Format("Playlist_Total", "1:35.000"), queue.QueueDurationText);
        queue.Selected = queue.Items[0];
        queue.RemoveCommand.Execute(null);
        Assert.Equal(UiText.Format("Playlist_Total", "0:40.000"), queue.QueueDurationText);
    }

    [Fact]
    public async Task MissingRestoredEntry_ShowsUnknownRatherThanIncompleteTotal()
    {
        await using var app = new AppHarness(register: path => Task.FromResult(path == _a.Path
            ? new RegistrationResult(path, _a, MediaError.None)
            : new RegistrationResult(path, null, MediaError.FileNotFound)),
            savedQueue: [new(_a.Path, TimeSpan.Zero), new(_b.Path, TimeSpan.Zero)]);
        await app.Main.InitializeAsync();
        Assert.Equal("—", app.Main.Playlist.Items[1].DurationText);
        Assert.Equal(UiText.Format("Playlist_Total", "—"), app.Main.Playlist.QueueDurationText);
        Assert.NotNull(app.Main.Playlist.Message);
    }

    [Fact]
    public async Task ProgramTime_FollowsPositionsEarlyCutsAndNaturalEnd()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.FromSeconds(10));
        await queue.EnqueueAsync(_b, TimeSpan.FromSeconds(20));
        await queue.SendHeadCommand.ExecuteAsync();
        var session = Assert.Single(app.Engine.Sessions);
        session.SetPosition(TimeSpan.FromSeconds(25));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:15", "1:30", "1:15"), queue.ProgramTimeText);
        await queue.SendHeadCommand.ExecuteAsync();
        session.SetPosition(TimeSpan.FromSeconds(30));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:25", "0:55", "0:30"), queue.ProgramTimeText);
        session.SetPosition(TimeSpan.FromSeconds(23));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:18", "0:55", "0:37"), queue.ProgramTimeText);
        session.Raise(ProgramEventKind.EndOfMedia);
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:55", "0:55", "0:00"), queue.ProgramTimeText);
        await app.Main.StopAsync();
        app.Main.Tick();
        Assert.Null(queue.ProgramTimeText);
    }

    [Fact]
    public async Task ProgramTime_AutomaticAdvanceCountsCompletedClipAndResetsForNewSession()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.FromSeconds(10));
        await queue.EnqueueAsync(_b, TimeSpan.FromSeconds(20));
        await queue.SendHeadCommand.ExecuteAsync();
        var session = Assert.Single(app.Engine.Sessions);
        session.Raise(ProgramEventKind.EndOfMedia);
        await TestAssets.Eventually(() => queue.IsEmpty);
        session.SetPosition(TimeSpan.FromSeconds(25));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:55", "1:30", "0:35"), queue.ProgramTimeText);
        await app.Main.StopAsync();
        await queue.EnqueueAsync(_c, TimeSpan.FromSeconds(30));
        await queue.SendHeadCommand.ExecuteAsync();
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:00", "0:30", "0:30"), queue.ProgramTimeText);
    }

    [Fact]
    public async Task ProgramTime_DoesNotMistakeNewGenerationOfSameClipForPreviousPosition()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.FromSeconds(10));
        await queue.EnqueueAsync(_a, TimeSpan.FromSeconds(20));
        await queue.SendHeadCommand.ExecuteAsync();
        var session = Assert.Single(app.Engine.Sessions);
        session.SetPosition(TimeSpan.FromSeconds(25));
        app.Main.Tick();
        session.SetStatusGeneration(2);
        session.SetPosition(TimeSpan.FromSeconds(22));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:15", "1:30", "1:15"), queue.ProgramTimeText);
        await queue.SendHeadCommand.ExecuteAsync();
        session.SetPosition(TimeSpan.FromSeconds(30));
        app.Main.Tick();
        Assert.Equal(UiText.Format("Program_TotalTime", "0:25", "0:55", "0:30"), queue.ProgramTimeText);
    }

    [Fact]
    public async Task EditStart_TargetsRestoredDuplicateWithoutChangingCue_AndRefreshesHeadPreview()
    {
        await using var app = new AppHarness(savedQueue: [new(_a.Path, TimeSpan.Zero), new(_a.Path, TimeSpan.FromSeconds(2))]);
        await app.Main.InitializeAsync();
        var queue = app.Main.Playlist;
        var first = queue.Items[0];
        var second = queue.Items[1];
        queue.Selected = first;
        var cue = app.Controller.Snapshot.Cue;
        app.Prompt.OnEditStart = current => current + TimeSpan.FromSeconds(5);
        await queue.EditStartAsync(second);

        Assert.Equal(cue, app.Controller.Snapshot.Cue);
        Assert.Equal(TimeSpan.FromSeconds(7), second.Thumbnail.Position);
        Assert.Equal([0d, 7d], Store(app).Load().Select(e => e.InPoint.TotalSeconds));

        await queue.EditStartAsync(first);
        Assert.Equal("0:05", app.Main.Cue.InPointText);
        Assert.Equal("0:05.000", app.Main.Cue.PreviewPositionText);
        Assert.Equal(TimeSpan.FromSeconds(5), app.Controller.Snapshot.Cue.RequestedIn);
        Assert.Equal([5d, 7d], Store(app).Load().Select(e => e.InPoint.TotalSeconds));
    }

    [Fact]
    public async Task EditStart_MissingRestoredEntryReportsFailureWithoutDisarmingHead()
    {
        await using var app = new AppHarness(
            register: path => Task.FromResult(path == _a.Path
                ? new RegistrationResult(path, _a, MediaError.None)
                : new RegistrationResult(path, null, MediaError.FileNotFound)),
            savedQueue: [new(_a.Path, TimeSpan.Zero), new(_b.Path, TimeSpan.Zero)]);
        await app.Main.InitializeAsync();
        var queue = app.Main.Playlist;
        var cue = app.Controller.Snapshot.Cue;
        await queue.EditStartAsync(queue.Items[1]);
        Assert.Equal(cue, app.Controller.Snapshot.Cue);
        Assert.True(queue.AutoAdvance);
        Assert.Contains(UiText.Describe(MediaError.FileNotFound), queue.Message);
    }

    [Fact]
    public async Task EditStart_DoesNotApplyToReplacementAfterAutoTake()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_b, TimeSpan.Zero);
        await queue.EnqueueAsync(_b, TimeSpan.Zero);
        var next = queue.Items[1];
        app.Prompt.OnEditStart = _ =>
        {
            Assert.Single(app.Engine.Sessions).Raise(ProgramEventKind.EndOfMedia);
            return TimeSpan.FromSeconds(8);
        };

        await queue.EditStartAsync(queue.Items[0]);
        Assert.Same(next, Assert.Single(queue.Items));
        Assert.Equal(TimeSpan.Zero, Assert.Single(Store(app).Load()).InPoint);
        Assert.Equal(UiText.Get("Playlist_EntryChanged"), queue.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(60)]
    [InlineData(-1)]
    public async Task EditStart_CancelOrInvalidTimePreservesOriginal(int? seconds)
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        var queue = app.Main.Playlist;
        var original = TimeSpan.FromMilliseconds(2450);
        await queue.EnqueueAsync(_a, original);
        app.Prompt.OnEditStart = _ => seconds is int s ? TimeSpan.FromSeconds(s) : null;
        await queue.EditStartAsync(queue.Items[0]);
        Assert.Equal(original, Assert.Single(Store(app).Load()).InPoint);
        Assert.Equal(original, app.Controller.Snapshot.Cue.RequestedIn);
    }

    [Fact]
    public async Task ManualTake_PopsOnlyWhenAcknowledged_AndCuesTheNextClipWhileLive()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.Zero);
        await queue.EnqueueAsync(_b, TimeSpan.FromSeconds(2));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Engine.OnCreateSession = s => s.TakeGate = gate;
        var take = app.Main.Cue.TakeCommand.ExecuteAsync();
        await queue.EnqueueAsync(_c, TimeSpan.Zero);
        queue.UpCommand.Execute(null);
        Assert.Equal([_a.Name, _b.Name, _c.Name], queue.Items.Select(i => i.Name));
        Assert.Equal(_a.Name, app.Main.Cue.ClipName);
        Assert.False(queue.SendHeadCommand.CanExecute(null));

        gate.SetResult();
        await take;
        Assert.Equal(_a, app.Controller.Snapshot.ProgramAsset);
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        Assert.Equal([_b.Path, _c.Path], Store(app).Load().Select(i => i.Path));
        await queue.SendHeadCommand.ExecuteAsync();
        Assert.Equal(_b, app.Controller.Snapshot.ProgramAsset);
        Assert.Equal(_c.Name, app.Main.Cue.ClipName);
        Assert.Equal(1, Assert.Single(app.Engine.Sessions).ConnectCalls);
    }

    [Fact]
    public async Task EditingAndReorderingDuplicateClips_PreservesEachInPoint_AndAdvancesFromTheTop()
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.Zero);
        await queue.EnqueueAsync(_a, TimeSpan.Zero);
        app.Main.Cue.InPointText = "0:02";
        await app.Main.Cue.ApplyInPointCommand.ExecuteAsync();
        queue.UpCommand.Execute(null);
        Assert.Equal("0:00", app.Main.Cue.InPointText);
        app.Main.Cue.InPointText = "0:13";
        await app.Main.Cue.ApplyInPointCommand.ExecuteAsync();
        Assert.Equal([13d, 2d], Store(app).Load().Select(e => e.InPoint.TotalSeconds));
        Assert.Equal(["0:13.000", "0:02.000"], queue.Items.Select(i => i.StartText));

        Assert.True(queue.AutoAdvance);
        Assert.Empty(app.Engine.Sessions);
        await app.Main.Cue.TakeCommand.ExecuteAsync();
        Assert.Equal(_a, app.Controller.Snapshot.ProgramAsset);
        Assert.Equal("0:02", app.Main.Cue.InPointText);
        var session = Assert.Single(app.Engine.Sessions);
        session.Raise(ProgramEventKind.EndOfMedia);
        await TestAssets.Eventually(() => queue.IsEmpty);
        Assert.Equal([13d, 2d], session.Taken.Select(item => item.RequestedIn.TotalSeconds));
        Assert.Equal(1, session.ConnectCalls);
        Assert.False(app.Main.Cue.HasCue);
        Assert.Empty(Store(app).Load());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectionOrTakeFailure_LeavesHeadAndSavedOrderIntact(bool connectFailure)
    {
        await using var app = new AppHarness();
        await app.Main.InitializeAsync();
        app.Apply();
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_a, TimeSpan.Zero);
        await queue.EnqueueAsync(_b, TimeSpan.Zero);
        queue.AutoAdvance = true;
        app.Engine.OnCreateSession = s =>
        {
            if (connectFailure) s.ConnectFailure = new OutputException(OutputError.ConnectFailed, "connect");
            else s.TakeFailure = new MediaException(MediaError.FileChanged);
        };
        await queue.SendHeadCommand.ExecuteAsync();
        Assert.False(queue.AutoAdvance);
        Assert.False(app.Main.IsOnAir);
        Assert.Equal(_a.Name, app.Main.Cue.ClipName);
        Assert.Equal([_a.Path, _b.Path], Store(app).Load().Select(e => e.Path));
        Assert.NotNull(queue.Message);
    }

    [Fact]
    public async Task OnlyNaturalEndWhileArmedAdvances()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        var queue = app.Main.Playlist;
        await queue.EnqueueAsync(_b, TimeSpan.Zero);
        await queue.EnqueueAsync(_c, TimeSpan.Zero);
        var session = Assert.Single(app.Engine.Sessions);
        queue.AutoAdvance = false;
        session.Raise(ProgramEventKind.EndOfMedia);
        queue.AutoAdvance = true;
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        Assert.Single(session.Taken);
        await app.Main.Cue.TakeCommand.ExecuteAsync();
        session.Raise(ProgramEventKind.EndOfMedia, generation: 1);
        session.Raise(ProgramEventKind.ReadFailed);
        Assert.Equal(ProgramState.Holding, app.Controller.Snapshot.State);
        Assert.Equal(_c.Name, Assert.Single(queue.Items).Name);
        Assert.Equal(2, session.Taken.Count);
    }

    [Theory]
    [InlineData("take")]
    [InlineData("disarm")]
    [InlineData("stop")]
    public async Task EofDuringSlowPreparation_OnlyTakesIfStillArmedAndHolding(string action)
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        var queue = app.Main.Playlist;
        queue.AutoAdvance = true;
        app.Engine.AutoComplete = false;
        var loading = queue.EnqueueAsync(_b, TimeSpan.FromSeconds(4));
        var session = Assert.Single(app.Engine.Sessions);
        session.Raise(ProgramEventKind.EndOfMedia);
        if (action == "disarm") queue.AutoAdvance = false;
        if (action == "stop") await app.Main.StopAsync();
        app.Engine.Pending[^1].Complete();
        await loading;
        if (action == "take")
        {
            await TestAssets.Eventually(() => queue.IsEmpty);
            Assert.Equal(_b, app.Controller.Snapshot.ProgramAsset);
            Assert.Equal(2, session.Taken.Count);
        }
        else
        {
            Assert.Single(session.Taken);
            Assert.Equal(_b.Name, Assert.Single(queue.Items).Name);
            Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        }
        Assert.Single(app.Engine.Sessions);
    }

    [Fact]
    public async Task RestoredQueue_ResolvesDurations_AndIgnoresLatePreparationAfterRemoval()
    {
        var slow = new TaskCompletionSource<RegistrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> opened = [];
        var at = TimeSpan.FromMilliseconds(2603);
        await using var app = new AppHarness(register: path =>
        {
            opened.Add(path);
            return path == _a.Path ? slow.Task : Task.FromResult(new RegistrationResult(path, _b, MediaError.None));
        }, savedQueue: [new(_a.Path, TimeSpan.Zero), new(_b.Path, at)]);
        var startup = app.Main.InitializeAsync();
        var queue = app.Main.Playlist;
        Assert.Equal([_a.Path, _b.Path], opened);
        Assert.Equal("0:57.397", queue.Items[1].DurationText);
        queue.Selected = queue.Items[0];
        queue.RemoveCommand.Execute(null);
        Assert.Equal([_a.Path, _b.Path], opened);
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        slow.SetResult(new(_a.Path, _a, MediaError.None));
        await startup;
        app.Apply();
        await queue.SendHeadCommand.ExecuteAsync();
        Assert.Equal(at, Assert.Single(Assert.Single(app.Engine.Sessions).Taken).RequestedIn);
        Assert.Empty(Store(app).Load());
        Assert.True(queue.AutoAdvance);
    }

    [Fact]
    public async Task HeadPreparationFailure_IsLoggedAndDoesNotSkipTheFailedRow()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(_a);
        var queue = app.Main.Playlist;
        queue.AutoAdvance = true;
        app.Engine.AutoComplete = false;
        var loading = queue.EnqueueAsync(_b, TimeSpan.Zero);
        await queue.EnqueueAsync(_c, TimeSpan.Zero);
        var session = Assert.Single(app.Engine.Sessions);
        session.Raise(ProgramEventKind.EndOfMedia);
        app.Engine.Pending[^1].Fail(MediaError.FileNotFound);
        await loading;
        Assert.False(queue.AutoAdvance);
        Assert.False(queue.SendHeadCommand.CanExecute(null));
        Assert.Equal(_b.Name, app.Main.Cue.ClipName);
        Assert.Equal([_b.Path, _c.Path], Store(app).Load().Select(i => i.Path));
        Assert.Contains(UiText.Describe(MediaError.FileNotFound), app.Main.Logs.Text);
        Assert.DoesNotContain(_b.Name, app.Main.Logs.Text);
        Assert.Single(session.Taken);
    }
}
