using System.IO;
using System.Text.Json;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

/// <summary>The media services the window uses. Tests pass fakes; the app uses <see cref="From(MediaEngine)"/>.</summary>
public sealed record MediaServices(
    Func<CancellationToken, Task<EngineStatus>> Check,
    Func<string, Task<RegistrationResult>> Register,
    PreviewPlayer? Preview,
    MonitorFrameSlot? ProgramMonitor)
{
    public static MediaServices From(MediaEngine engine) => new(
        engine.CheckAsync, path => engine.RegisterAsync(path), engine.CreatePreview(), engine.ProgramMonitor);
}

/// <summary>
/// The window: the common status bar (REQ-007), the dashboard and the settings tab. Controller events arrive on
/// any thread and are posted to the UI thread; positions and levels are polled by <see cref="Tick"/>.
/// </summary>
public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly PlayoutController _controller;
    private readonly IUserPrompt _prompt;
    private readonly IUiDispatcher _ui;
    private readonly MediaServices _media;
    private readonly FrameSurface? _programSurface;

    private PlayoutSnapshot _snapshot;
    private EngineStatus? _engine;
    private bool _disposed;
    private string _stateName = string.Empty;
    private string _statusDetail = string.Empty;
    private string? _recoveryText;

    public MainViewModel(
        PlayoutController controller, SettingsStore store, IUserPrompt prompt, IUiDispatcher ui, MediaServices media,
        string? stillImagePath = null, string? uiLanguage = null)
    {
        _controller = controller;
        _prompt = prompt;
        _ui = ui;
        _media = media;
        _snapshot = controller.Snapshot;
        _programSurface = media.ProgramMonitor is null ? null : new FrameSurface(media.ProgramMonitor);
        FrameSurface? previewSurface = media.Preview is null ? null : new FrameSurface(media.Preview.Frames);

        Settings = new StreamingSettingsViewModel(controller, store, prompt, stillImagePath, uiLanguage);
        Thumbnails = new ThumbnailCache(media.Register);
        Program = new ProgramMonitorViewModel(controller, () => Settings.Still) { Image = _programSurface?.Bitmap };
        Playlist = new PlaylistViewModel(controller,
            new PlaylistStore(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(store.FilePath)!, "playlist.json")),
            media.Register, () => IsEngineReady, Logs.PlaylistFailed, prompt);
        Cue = new CueViewModel(Playlist, media.Preview, previewSurface, ui);
        Pool = new MediaPoolViewModel(media.Register, prompt, asset => Playlist.EnqueueAsync(asset, TimeSpan.Zero));
        SaveShowCommand = new AsyncRelayCommand(SaveShowAsync);
        LoadShowCommand = new AsyncRelayCommand(LoadShowAsync, CanLoadShow);
        StopCommand = new AsyncRelayCommand(StopAsync, () => _snapshot.CanStop);
        CueRecoveryCommand = new AsyncRelayCommand(CueRecoveryAsync, () => RecoveryCandidate is not null);

        Program.PropertyChanged += Logs.OnProgramChanged;
        Pool.RegistrationFailed += Logs.RegistrationFailed;
        Cue.PreviewFailed += Logs.PreviewFailed;
        Cue.InPointRejected += Logs.InPointRejected;
        Settings.ValidationFailed += Logs.SettingsInvalid;
        Settings.SaveFailed += Logs.SettingsSaveFailed;
        Settings.PlaintextApplied += Logs.PlaintextApplied;
        _controller.Changed += OnControllerChanged;
        Logs.ObservePlayout(_controller, _ui);
        Refresh();
    }

    public StreamingSettingsViewModel Settings { get; }

    public ProgramMonitorViewModel Program { get; }

    public CueViewModel Cue { get; }

    public MediaPoolViewModel Pool { get; }

    internal ThumbnailCache Thumbnails { get; }

    public PlaylistViewModel Playlist { get; }

    public AsyncRelayCommand SaveShowCommand { get; }

    public AsyncRelayCommand LoadShowCommand { get; }

    public AsyncRelayCommand StopCommand { get; }

    public AsyncRelayCommand CueRecoveryCommand { get; }

    public LogsViewModel Logs { get; } = new();

    public bool IsOnAir => _snapshot.IsOnAir;

    public ProgramState State => _snapshot.State;

    public string StateName
    {
        get => _stateName;
        private set => Set(ref _stateName, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set => Set(ref _statusDetail, value);
    }

    /// <summary>True once the startup check passed. Until then, and if it fails, Take stays disabled (CON-004).</summary>
    public bool IsEngineReady => _engine?.IsReady == true;

    /// <summary>Shown while the startup check runs and when it fails; null when sending is possible.</summary>
    public string? EngineText => _engine switch
    {
        null => UiText.Get("Engine_Checking"),
        { IsReady: true } => null,
        _ => UiText.Format("Engine_Blocked", UiText.Describe(_engine.Health)),
    };

    /// <summary>"Last position sent: B.mp4 at 2:41". This is what was handed to the network, not what viewers saw.</summary>
    public string? RecoveryText
    {
        get => _recoveryText;
        private set => Set(ref _recoveryText, value);
    }

    private ProgramPosition? RecoveryCandidate =>
        _snapshot.State == ProgramState.Faulted ? _snapshot.RecoveryCandidate : null;

    private async Task SaveShowAsync()
    {
        if (_prompt.PickShowFile(save: true) is not { } path || _disposed) return;
        var show = new ShowFile(ShowFile.CurrentVersion, Pool.Items.Select(i => i.Path).ToArray(),
            Playlist.Items.Select(i => i.Entry).ToArray());
        try
        {
            await show.SaveAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_disposed) _prompt.ShowError(UiText.Get("Show_SaveError"));
        }
    }

    private bool CanLoadShow() => !_disposed && _controller.Snapshot is { CanEditSettings: true, IsTaking: false };

    private async Task LoadShowAsync()
    {
        if (_prompt.PickShowFile(save: false) is not { } path) return;
        ShowFile show;
        try
        {
            show = await ShowFile.LoadAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            if (!_disposed) _prompt.ShowError(UiText.Get("Show_LoadError"));
            return;
        }

        if (_disposed) return;
        if ((!Pool.IsEmpty || !Playlist.IsEmpty) && !_prompt.Confirm(UiText.Get("Show_Replace"))) return;
        if (!CanLoadShow() || !Playlist.CanEdit)
        {
            if (!_disposed) _prompt.ShowError(UiText.Get("Show_LoadBlocked"));
            return;
        }

        await Task.WhenAll(Playlist.ReplaceAsync(show.Playlist), Pool.ReplaceAsync(show.MediaPool));
    }

    /// <summary>Runs the startup check (CON-004). Registration and preview work even when sending is blocked.</summary>
    public async Task InitializeAsync()
    {
        Task restorePreview = Playlist.PrepareHeadAsync();
        EngineStatus status;
        try
        {
            status = await _media.Check(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            status = new EngineStatus(EngineHealth.SelfTestFailed);
        }

        _engine = status;
        if (!status.IsReady)
        {
            Logs.EngineFailed(status.Health);
        }

        OnPropertyChanged(nameof(EngineText));
        OnPropertyChanged(nameof(IsEngineReady));
        Playlist.Update();
        await restorePreview;
    }

    /// <summary>Called by the UI timer (about 30 times a second).</summary>
    public void Tick()
    {
        if (_disposed)
        {
            return;
        }

        _programSurface?.Update();
        Cue.Tick();
        Program.Update(_snapshot, _controller.ProgramStatus);
    }

    /// <summary>Stops on an orderly path after confirmation; the cue is kept (REQ-007).</summary>
    public async Task StopAsync()
    {
        if (!_snapshot.CanStop || !_prompt.Confirm(UiText.Get("Confirm_Stop")))
        {
            return;
        }

        await _controller.StopAsync();
    }

    /// <summary>Asks before closing while connecting or streaming. Returns false to keep the window open.</summary>
    public bool ConfirmClose() => !_controller.Snapshot.CanStop || _prompt.Confirm(UiText.Get("Confirm_ExitWhileLive"));

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Playlist.Dispose();
        _controller.Changed -= OnControllerChanged;
        await _controller.DisposeAsync();
        Cue.Dispose();
    }

    private Task CueRecoveryAsync() =>
        RecoveryCandidate is { } candidate
            ? Playlist.EnqueueAsync(candidate.Asset, candidate.Position, atFront: true)
            : Task.CompletedTask;

    private void OnControllerChanged(object? sender, EventArgs e)
    {
        Logs.ObservePlayout(_controller, _ui);
        _ui.Post(() =>
        {
            if (!_disposed)
            {
                Refresh();
            }
        });
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(EngineText));
        Settings.RefreshLanguage();
        foreach (var item in Pool.Items) item.RefreshLanguage();
        Playlist.RefreshLanguage();
        Cue.RefreshLanguage();
        Program.RefreshLanguage();
        Refresh();
    }

    private void Refresh()
    {
        _snapshot = _controller.Snapshot;
        PlayoutSnapshot s = _snapshot;
        Settings.Update(s);
        Cue.Update(s);
        Program.Update(s, _controller.ProgramStatus);

        string? target = Settings.AppliedTarget?.ToString();
        StateName = UiText.Describe(s.State);
        StatusDetail = s.State switch
        {
            ProgramState.Idle when target is null => UiText.Get("Status_NoTarget"),
            ProgramState.Idle => UiText.Format("Status_ReadyToSend", target),
            ProgramState.Connecting => UiText.Format("Status_Connecting", target),
            ProgramState.Live => UiText.Format("Status_Live", target),
            ProgramState.Holding => HoldingText(s),
            ProgramState.Stopping => UiText.Get("Status_Stopping"),
            ProgramState.Faulted => UiText.Format("Status_Faulted", UiText.Describe(s.Fault)),
            _ => string.Empty,
        };
        if (s.IsOnAir && s.Emergency.Still is not null)
            StatusDetail += " " + UiText.Get("Still_OnAir");
        else if (s.IsOnAir && s.Emergency.FadeToBlack)
            StatusDetail += " " + UiText.Get("Fade_Active");

        RecoveryText = RecoveryCandidate is { } candidate
            ? UiText.Format("Status_Recovery", candidate.Asset.Name, TimeFormat.MinutesSeconds(candidate.Position))
            : null;

        OnPropertyChanged(nameof(IsOnAir));
        OnPropertyChanged(nameof(State));
        StopCommand.NotifyCanExecuteChanged();
        CueRecoveryCommand.NotifyCanExecuteChanged();
        LoadShowCommand.NotifyCanExecuteChanged();
        Playlist.Update();
    }

    private static string HoldingText(PlayoutSnapshot s)
    {
        string name = s.HoldReason?.Asset?.Name ?? s.ProgramAsset?.Name ?? string.Empty;
        return s.HoldReason is { Kind: ProgramEventKind.ReadFailed } reason
            ? UiText.Format("Status_HoldingReadFailed", name, UiText.Describe(reason.MediaError))
            : UiText.Format("Status_HoldingEnd", name);
    }
}
