using System.Windows.Media;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.Core;

namespace TallyCaster.App.ViewModels;

/// <summary>
/// The program monitor, top right (REQ-006, REQ-007). It shows the frames the session encodes, not a separate
/// playback of the file. The red frame and "● ON AIR" follow <see cref="PlayoutSnapshot.IsOnAir"/> only.
/// </summary>
public sealed class ProgramMonitorViewModel : ObservableObject
{
    public const double MeterFloorDbfs = -60;

    private ImageSource? _image;
    private bool _isOnAir;
    private string _tallyText = UiText.Describe(ProgramState.Idle);
    private string? _overlayText = UiText.Get("Program_NotSending");
    private string _clipName = string.Empty;
    private string _positionText = string.Empty;
    private bool _isHolding;
    private double _audioLevel = MeterFloorDbfs;
    private string _detailText = string.Empty;
    private bool _isAboveTarget;
    private readonly PlayoutController? _controller;
    private readonly Func<ProgramStill?>? _getStill;
    private EmergencyOutput _emergency = EmergencyOutput.Normal;
    private long _transportTakeId;
    private bool _transportAvailable;
    private bool _transportEnabled;
    private bool _transportBusy;
    private bool _isPaused;
    private Func<string>? _transportError;

    public ProgramMonitorViewModel() : this(null) { }

    public ProgramMonitorViewModel(PlayoutController? controller, Func<ProgramStill?>? getStill = null)
    {
        _controller = controller;
        _getStill = getStill;
        StillCommand = new(() => SetEmergency(_emergency with { Still = _emergency.Still is null ? _getStill?.Invoke() : null }),
            () => IsOnAir && _controller is not null && (_emergency.Still is not null || _getStill?.Invoke() is not null));
        FadeCommand = new(() => SetEmergency(_emergency with { FadeToBlack = !_emergency.FadeToBlack }),
            () => IsOnAir && _controller is not null && _emergency.Still is null);
        PlayCommand = Command(ProgramTransport.Play);
        PauseCommand = Command(ProgramTransport.Pause);
        RewindCommand = Command(ProgramTransport.Rewind);
        FastForwardCommand = Command(ProgramTransport.FastForward);
    }

    public AsyncRelayCommand PlayCommand { get; }
    public AsyncRelayCommand PauseCommand { get; }
    public AsyncRelayCommand RewindCommand { get; }
    public AsyncRelayCommand FastForwardCommand { get; }
    public RelayCommand StillCommand { get; }
    public RelayCommand FadeCommand { get; }
    public string StillAction => UiText.Get(_emergency.Still is null ? "Still_Send" : "Still_Release");
    public string FadeAction => UiText.Get(_emergency.FadeToBlack ? "Fade_In" : "Fade_Out");

    private void SetEmergency(EmergencyOutput output)
    {
        if (!_controller!.TrySetEmergency(output))
            Update(_controller.Snapshot, _controller.ProgramStatus);
    }

    public bool CanEnableTransport => _transportAvailable && !_transportBusy;

    /// <summary>Deliberate opt-in for this take only; disarming never changes the picture.</summary>
    public bool TransportEnabled
    {
        get => _transportEnabled;
        set
        {
            if (value == _transportEnabled || (value && (!CanEnableTransport || !_controller!.TryArmTransport(_transportTakeId))))
            {
                return;
            }

            if (!value)
            {
                _controller?.DisarmTransport(_transportTakeId);
            }

            Set(ref _transportEnabled, value);
            NotifyTransportCommands();
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set => Set(ref _isPaused, value);
    }

    /// <summary>Safe to log: only localized operation captions and error categories, never exception text.</summary>
    public string? TransportErrorText => _transportError?.Invoke();

    // Refresh all bindings without reporting the existing transport error as a new log entry.
    internal void RefreshLanguage() => OnPropertyChanged(string.Empty);

    public ImageSource? Image
    {
        get => _image;
        set => Set(ref _image, value);
    }

    public bool IsOnAir
    {
        get => _isOnAir;
        private set => Set(ref _isOnAir, value);
    }

    /// <summary>"● ON AIR" while on air, otherwise the state name (REQ-007).</summary>
    public string TallyText
    {
        get => _tallyText;
        private set => Set(ref _tallyText, value);
    }

    /// <summary>Text over the picture when nothing is being sent: the state name, or "Disconnected" after a fault.</summary>
    public string? OverlayText
    {
        get => _overlayText;
        private set => Set(ref _overlayText, value);
    }

    public string ClipName
    {
        get => _clipName;
        private set => Set(ref _clipName, value);
    }

    public string PositionText
    {
        get => _positionText;
        private set => Set(ref _positionText, value);
    }

    public bool IsHolding
    {
        get => _isHolding;
        private set => Set(ref _isHolding, value);
    }

    /// <summary>Program audio level in dBFS, clamped to <see cref="MeterFloorDbfs"/>..0.</summary>
    public double AudioLevel
    {
        get => _audioLevel;
        private set => Set(ref _audioLevel, value);
    }

    /// <summary>"720p · 30 fps · 2,000 / 128 kbps · video bitrate: 2,020 kbps" (REQ-009).</summary>
    public string DetailText
    {
        get => _detailText;
        private set => Set(ref _detailText, value);
    }

    /// <summary>The measured video bitrate is more than 15% above the setting. Informational only.</summary>
    public bool IsAboveTarget
    {
        get => _isAboveTarget;
        private set => Set(ref _isAboveTarget, value);
    }

    public void Update(PlayoutSnapshot snapshot, ProgramStatus? status)
    {
        UpdateTransport(snapshot, status);
        EmergencyOutput emergency = snapshot.IsOnAir ? snapshot.Emergency : EmergencyOutput.Normal;
        if (IsOnAir != snapshot.IsOnAir || _emergency != emergency)
        {
            IsOnAir = snapshot.IsOnAir;
            _emergency = emergency;
            OnPropertyChanged(nameof(StillAction));
            OnPropertyChanged(nameof(FadeAction));
            StillCommand.NotifyCanExecuteChanged();
            FadeCommand.NotifyCanExecuteChanged();
        }
        TallyText = snapshot.IsOnAir ? UiText.Get("Status_OnAir") : UiText.Describe(snapshot.State);
        OverlayText = snapshot.State switch
        {
            ProgramState.Live or ProgramState.Holding => null,
            ProgramState.Faulted => UiText.Get("Status_Disconnected"),
            ProgramState.Idle => UiText.Get("Program_NotSending"),
            _ => UiText.Describe(snapshot.State),
        };

        if (status is null || !snapshot.IsOnAir)
        {
            // After a fault the last clip and position stay visible under "Disconnected".
            if (snapshot.State == ProgramState.Idle)
            {
                ClipName = string.Empty;
                PositionText = string.Empty;
            }

            IsHolding = false;
            AudioLevel = MeterFloorDbfs;
            DetailText = string.Empty;
            IsAboveTarget = false;
            return;
        }

        IsHolding = _emergency.Still is null && (status.IsHolding || snapshot.State == ProgramState.Holding);
        if (status.Asset is { } asset)
        {
            ClipName = asset.Name;
            PositionText = UiText.Format(
                "Program_Position", TimeFormat.MinutesSeconds(status.Position), TimeFormat.MinutesSeconds(status.Remaining));
        }

        AudioLevel = Math.Clamp(status.AudioLevelDbfs ?? MeterFloorDbfs, MeterFloorDbfs, 0);
        string measured = status.MeasuredVideoKbps is { } kbps ? UiText.Kbps(kbps) : UiText.Get("Program_Measuring");
        DetailText = UiText.Format(
            "Program_Details", UiText.Number(status.Quality.VideoKbps), UiText.Number(status.Quality.AudioKbps), measured);
        IsAboveTarget = status.MeasuredAboveTarget;
    }

    private AsyncRelayCommand Command(ProgramTransport operation) => new(
        () => RunTransportAsync(operation),
        () => CanEnableTransport && TransportEnabled && operation switch
        {
            ProgramTransport.Play => IsPaused,
            ProgramTransport.Pause => !IsPaused,
            _ => true,
        });

    private async Task RunTransportAsync(ProgramTransport operation)
    {
        long id = _transportTakeId;
        _transportBusy = true;
        Set(ref _transportError, null, nameof(TransportErrorText));
        NotifyTransportCommands();
        try
        {
            await _controller!.TransportAsync(id, operation);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string reasonKey = ex switch
            {
                MediaException media => "MediaError_" + media.Error,
                OutputException output => "OutputError_" + output.Error,
                _ => "MediaError_Unknown",
            };
            _transportError = () => UiText.Format("Transport_Failed", UiText.Get($"Transport_{operation}"), UiText.Get(reasonKey));
            OnPropertyChanged(nameof(TransportErrorText));
        }
        finally
        {
            _transportBusy = false;
            UpdateTransport(_controller!.Snapshot, _controller.ProgramStatus);
            NotifyTransportCommands();
        }
    }

    private void UpdateTransport(PlayoutSnapshot snapshot, ProgramStatus? status)
    {
        bool available = _controller is not null && snapshot.State == ProgramState.Live && !snapshot.IsTaking &&
            status is { IsHolding: false, Asset: not null } && status.Asset == snapshot.ProgramAsset;
        if (snapshot.ProgramTakeId != _transportTakeId)
        {
            Set(ref _transportError, null, nameof(TransportErrorText));
        }

        if (snapshot.ProgramTakeId != _transportTakeId || !available)
        {
            TransportEnabled = false;
            _transportTakeId = snapshot.ProgramTakeId;
        }

        bool changed = _transportAvailable != available;
        _transportAvailable = available;
        bool paused = snapshot.State == ProgramState.Live && status?.IsPaused == true;
        if (paused != IsPaused || changed)
        {
            IsPaused = paused;
            NotifyTransportCommands();
        }
    }

    private void NotifyTransportCommands()
    {
        OnPropertyChanged(nameof(CanEnableTransport));
        PlayCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        RewindCommand.NotifyCanExecuteChanged();
        FastForwardCommand.NotifyCanExecuteChanged();
    }
}
