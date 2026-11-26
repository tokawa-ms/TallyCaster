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
    private string? _engineText = UiText.Get("Engine_Checking");
    private string? _recoveryText;

    public MainViewModel(
        PlayoutController controller, SettingsStore store, IUserPrompt prompt, IUiDispatcher ui, MediaServices media)
    {
        _controller = controller;
        _prompt = prompt;
        _ui = ui;
        _media = media;
        _snapshot = controller.Snapshot;
        _programSurface = media.ProgramMonitor is null ? null : new FrameSurface(media.ProgramMonitor);
        FrameSurface? previewSurface = media.Preview is null ? null : new FrameSurface(media.Preview.Frames);

        Settings = new StreamingSettingsViewModel(controller, store, prompt);
        Program = new ProgramMonitorViewModel { Image = _programSurface?.Bitmap };
        Cue = new CueViewModel(controller, media.Preview, previewSurface, ui, () => IsEngineReady);
        Pool = new MediaPoolViewModel(media.Register, prompt, asset => CueAsync(asset, TimeSpan.Zero));
        StopCommand = new AsyncRelayCommand(StopAsync, () => _snapshot.CanStop);
        CueRecoveryCommand = new AsyncRelayCommand(CueRecoveryAsync, () => RecoveryCandidate is not null);

        _controller.Changed += OnControllerChanged;
        Refresh();
    }

    public StreamingSettingsViewModel Settings { get; }

    public ProgramMonitorViewModel Program { get; }

    public CueViewModel Cue { get; }

    public MediaPoolViewModel Pool { get; }

    public AsyncRelayCommand StopCommand { get; }

    public AsyncRelayCommand CueRecoveryCommand { get; }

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
    public string? EngineText
    {
        get => _engineText;
        private set => Set(ref _engineText, value);
    }

    /// <summary>"Last position sent: B.mp4 at 2:41". This is what was handed to the network, not what viewers saw.</summary>
    public string? RecoveryText
    {
        get => _recoveryText;
        private set => Set(ref _recoveryText, value);
    }

    private ProgramPosition? RecoveryCandidate =>
        _snapshot.State == ProgramState.Faulted ? _snapshot.RecoveryCandidate : null;

    /// <summary>Runs the startup check (CON-004). Registration and preview work even when sending is blocked.</summary>
    public async Task InitializeAsync()
    {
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
        EngineText = status.IsReady ? null : UiText.Format("Engine_Blocked", UiText.Describe(status.Health));
        OnPropertyChanged(nameof(IsEngineReady));
        Cue.NotifyCommands();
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

    /// <summary>
    /// Puts <paramref name="asset"/> in the cue slot. An occupied slot is replaced only after confirmation
    /// (REQ-003); the program does not change.
    /// </summary>
    public async Task CueAsync(MediaAsset asset, TimeSpan inPoint)
    {
        PlayoutSnapshot snapshot = _controller.Snapshot;
        if (!snapshot.CanEditCue)
        {
            Cue.MessageText = UiText.Get("Cue_Busy");
            return;
        }

        MediaAsset? current = snapshot.Cue.Asset;
        if (current is not null && !_prompt.Confirm(UiText.Format("Confirm_ReplaceCue", current.Name, asset.Name)))
        {
            return;
        }

        Cue.MessageText = null;
        Task<CueRequestResult> preparation = _controller.PrepareAsync(asset, inPoint);
        if (ReferenceEquals(current, asset))
        {
            // The same clip again: the preview stays open, so move it to the new start position.
            Cue.SeekPreview(inPoint);
        }

        if (await preparation == CueRequestResult.Busy)
        {
            Cue.MessageText = UiText.Get("Cue_Busy");
        }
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
        _controller.Changed -= OnControllerChanged;
        await _controller.DisposeAsync();
        Cue.Dispose();
    }

    private Task CueRecoveryAsync() =>
        RecoveryCandidate is { } candidate ? CueAsync(candidate.Asset, candidate.Position) : Task.CompletedTask;

    private void OnControllerChanged(object? sender, EventArgs e) => _ui.Post(() =>
    {
        if (!_disposed)
        {
            Refresh();
        }
    });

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

        RecoveryText = RecoveryCandidate is { } candidate
            ? UiText.Format("Status_Recovery", candidate.Asset.Name, TimeFormat.MinutesSeconds(candidate.Position))
            : null;

        OnPropertyChanged(nameof(IsOnAir));
        OnPropertyChanged(nameof(State));
        StopCommand.NotifyCanExecuteChanged();
        CueRecoveryCommand.NotifyCanExecuteChanged();
    }

    private static string HoldingText(PlayoutSnapshot s)
    {
        string name = s.HoldReason?.Asset?.Name ?? s.ProgramAsset?.Name ?? string.Empty;
        return s.HoldReason is { Kind: ProgramEventKind.ReadFailed } reason
            ? UiText.Format("Status_HoldingReadFailed", name, UiText.Describe(reason.MediaError))
            : UiText.Format("Status_HoldingEnd", name);
    }
}
