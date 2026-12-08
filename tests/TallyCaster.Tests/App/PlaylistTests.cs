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

        queue.AutoAdvance = true;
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
    public async Task RestoredQueue_CuesOnlyItsHead_AndIgnoresLatePreparationAfterRemoval()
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
        Assert.Equal([_a.Path], opened);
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
        Assert.False(queue.AutoAdvance);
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
