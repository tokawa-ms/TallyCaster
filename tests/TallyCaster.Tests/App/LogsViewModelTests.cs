using System.Collections.Concurrent;
using TallyCaster.App.Localization;
using TallyCaster.App.Services;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

public sealed class LogsViewModelTests
{
    private const string Secret = "private-clip-or-key-42";
    private static readonly MediaAsset Asset = TestAssets.Create(Secret, TimeSpan.FromMinutes(2));

    private static string[] Lines(LogsViewModel logs) => logs.Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task BitratePolling_LogsEachRisingEdgeOnce()
    {
        using var culture = CultureScope.Use("en-US");
        await using var app = new AppHarness();
        await app.GoLiveAsync(Asset);
        var live = app.Controller.Snapshot;
        foreach (bool high in new[] { false, true, true, true, false, true })
        {
            app.Main.Program.Update(live, new ProgramStatus(Asset, TimeSpan.Zero, false, null, live.Quality, high ? 2600 : 1900, high));
        }

        var lines = Lines(app.Main.Logs);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line =>
        {
            Assert.Matches(@"^\[\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}\] Warning: ", line);
            Assert.Contains(UiText.Get("Program_AboveTarget"), line, StringComparison.Ordinal);
            Assert.Contains("2,600 kbps", line, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task OutputFault_RecordsBothFailedAttemptsButNotOtherChangesWhileFaulted()
    {
        var dispatcher = new BufferedDispatcher();
        await using var app = new AppHarness(dispatcher: dispatcher);
        app.Apply(url: $"rtmps://server.example/live/{Secret}", key: Secret);
        await app.Main.Playlist.EnqueueAsync(Asset, TimeSpan.Zero);
        app.Engine.OnCreateSession = s => s.ConnectFailure = new OutputException(OutputError.TlsFailed, Secret);

        for (int i = 0; i < 2; ++i)
        {
            Assert.Equal(TakeResult.OutputFailed, await app.Controller.TakeAsync());
            app.Settings.ApplyCommand.Execute(null);
            app.Main.Tick();
        }

        dispatcher.Drain();
        var lines = Lines(app.Main.Logs);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.EndsWith(UiText.Format("Status_Faulted", UiText.Describe(OutputError.TlsFailed)), line, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, app.Main.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransportFailures_RecordEachCommandWithoutItsRawException()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(Asset);
        app.Engine.Sessions[0].TransportFailure = new IOException(Secret);
        app.Main.Program.TransportEnabled = true;
        for (int i = 0; i < 2; ++i)
        {
            await app.Main.Program.RewindCommand.ExecuteAsync();
            app.Main.Tick();
        }

        string message = UiText.Format("Transport_Failed", UiText.Get("Transport_Rewind"), UiText.Describe(MediaError.Unknown));
        var lines = Lines(app.Main.Logs);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.EndsWith(message, line, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, app.Main.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedPreparationsDuringAReadFailure_RecordEachRevisionAndOneHold()
    {
        await using var app = new AppHarness();
        await app.GoLiveAsync(Asset);
        app.Engine.Sessions[0].Raise(ProgramEventKind.ReadFailed);
        app.Engine.AutoComplete = false;
        for (int i = 0; i < 2; ++i)
        {
            var prepare = i == 0 ? app.Main.Playlist.EnqueueAsync(Asset, TimeSpan.Zero)
                : app.Main.Cue.ApplyInPointCommand.ExecuteAsync();
            app.Engine.Pending[^1].Fail(MediaError.FileChanged);
            await prepare;
            app.Main.Tick();
        }

        string[] lines = Lines(app.Main.Logs);
        Assert.Collection(lines,
            read => Assert.EndsWith(UiText.Format("Log_ReadFailed", UiText.Describe(MediaError.ReadFailed)), read, StringComparison.Ordinal),
            FailedPreparation, FailedPreparation);
        Assert.DoesNotContain(Secret, app.Main.Logs.Text, StringComparison.Ordinal);

        static void FailedPreparation(string line) => Assert.EndsWith(
            UiText.Format("Log_CueFailed", UiText.Describe(MediaError.FileChanged)), line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SourceFailures_LogCategoriesWithoutRawErrorsOrUserInput()
    {
        await using var app = new AppHarness(_ => throw new DllNotFoundException(Secret),
            register: _ => throw new IOException(Secret));
        await app.Main.InitializeAsync();
        app.Apply($"https://server.example/{Secret}", Secret);
        app.Settings.ApplyCommand.Execute(null);
        await app.Main.Pool.AddAsync([Asset.Path, Asset.Path + ".other"]);

        Assert.Collection(Lines(app.Main.Logs),
            engine => Assert.EndsWith(UiText.Describe(EngineHealth.SelfTestFailed), engine, StringComparison.Ordinal),
            Validation, Validation, Registration, Registration);
        Assert.DoesNotContain(Secret, app.Main.Logs.Text, StringComparison.Ordinal);

        static void Validation(string line) => Assert.EndsWith(UiText.Describe(IngestTargetError.UnsupportedScheme), line, StringComparison.Ordinal);
        static void Registration(string line) => Assert.EndsWith(UiText.Describe(MediaError.Unknown), line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidStart_LogsTheReasonButNotTheEnteredText()
    {
        await using var app = new AppHarness();
        await app.Main.Playlist.EnqueueAsync(Asset, TimeSpan.Zero);
        app.Main.Cue.InPointText = Secret;
        await app.Main.Cue.ApplyInPointCommand.ExecuteAsync();
        Assert.EndsWith(UiText.Describe(InPointError.Format, Asset.Duration), Assert.Single(Lines(app.Main.Logs)), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, app.Main.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void History_WhenFull_EvictsTheOldestEntry()
    {
        var logs = new LogsViewModel();
        logs.SettingsSaveFailed();
        for (int i = 0; i < LogsViewModel.Capacity; ++i)
        {
            logs.PreviewFailed(MediaError.DecodeFailed);
        }

        string[] lines = Lines(logs);
        Assert.Equal(LogsViewModel.Capacity, lines.Length);
        Assert.All(lines, line => Assert.EndsWith(UiText.Format("Cue_PreviewError", UiText.Describe(MediaError.DecodeFailed)), line, StringComparison.Ordinal));
    }

    private sealed class BufferedDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        public void Post(Action action) => _pending.Enqueue(action);

        public void Drain()
        {
            while (_pending.TryDequeue(out var action))
            {
                action();
            }
        }
    }
}
