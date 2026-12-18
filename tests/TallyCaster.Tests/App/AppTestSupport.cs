using System.Globalization;
using TallyCaster.App.Services;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;
using TallyCaster.Media;
using TallyCaster.Tests.Fakes;

namespace TallyCaster.Tests.App;

/// <summary>
/// Sets the UI and formatting culture for one test. Culture flows with the async context, so parallel test
/// classes do not see each other's setting. <c>Strings.Culture</c> stays null, as UiText then follows the thread.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private CultureScope(string name)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static CultureScope Use(string name) => new(name);

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }
}

/// <summary>Answers confirmations from a queue (yes when empty) and records the questions.</summary>
internal sealed class FakePrompt : IUserPrompt
{
    public Queue<bool> Answers { get; } = new();

    public List<string> Questions { get; } = [];

    public List<string> Files { get; } = [];

    public bool Confirm(string message)
    {
        Questions.Add(message);
        return Answers.Count == 0 || Answers.Dequeue();
    }

    public IReadOnlyList<string> PickMediaFiles() => Files;

    public string? PickStillImage() => Files.FirstOrDefault();

    public Func<TimeSpan, TimeSpan?>? OnEditStart { get; set; }

    public TimeSpan? EditStart(string name, TimeSpan current, TimeSpan duration) => OnEditStart?.Invoke(current);

    public DateTimeOffset? ScheduledTime { get; set; }
    public DateTimeOffset? ScheduleStart(string clip, string destination) => ScheduledTime;

    public string? ShowPath { get; set; }
    public string? Error { get; private set; }
    public string? PickShowFile(bool save) => ShowPath;
    public void ShowError(string message) => Error = message;
}

/// <summary>A main view model over the fake engine, without WPF bitmaps or the native media engine.</summary>
internal sealed class AppHarness : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TallyCasterTests", Guid.NewGuid().ToString("N"));

    public AppHarness(Func<CancellationToken, Task<EngineStatus>>? check = null,
        Func<string, Task<RegistrationResult>>? register = null, IUiDispatcher? dispatcher = null,
        IEnumerable<PlaylistEntry>? savedQueue = null, TimeProvider? clock = null)
    {
        Store = new SettingsStore(Path.Combine(_directory, "settings.json"));
        if (savedQueue is not null) new PlaylistStore(Path.Combine(_directory, "playlist.json")).Save(savedQueue);
        Controller = new PlayoutController(Engine, Store.Load());
        var media = new MediaServices(
            check ?? (_ => Task.FromResult(new EngineStatus(EngineHealth.Ready))),
            register ?? (path => Task.FromResult(new RegistrationResult(path, TestAssets.Create(Path.GetFileNameWithoutExtension(path), TimeSpan.FromMinutes(1)), MediaError.None))),
            null,
            null);
        Main = new MainViewModel(Controller, Store, Prompt, dispatcher ?? InlineDispatcher.Instance, media, clock: clock);
    }

    public FakeEngine Engine { get; } = new();

    public FakePrompt Prompt { get; } = new();

    public SettingsStore Store { get; }

    public PlayoutController Controller { get; }

    public MainViewModel Main { get; }

    public StreamingSettingsViewModel Settings => Main.Settings;

    /// <summary>Applies a destination through the settings tab, as the user would.</summary>
    public void Apply(string url = "rtmps://ingest.example.test/live", string key = "dummy-key")
    {
        Settings.ServerUrl = url;
        Settings.SetStreamKey(key);
        Settings.ApplyCommand.Execute(null);
    }

    /// <summary>Applies a destination, cues <paramref name="asset"/> and takes it with the Take button.</summary>
    public async Task GoLiveAsync(MediaAsset asset)
    {
        await Main.InitializeAsync();
        Apply();
        await Main.Playlist.EnqueueAsync(asset, TimeSpan.Zero);
        Assert.True(Main.Cue.TakeCommand.CanExecute(null));
        await Main.Cue.TakeCommand.ExecuteAsync();
        await TestAssets.Eventually(() => Main.State == ProgramState.Live);
    }

    public async ValueTask DisposeAsync()
    {
        await Main.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
