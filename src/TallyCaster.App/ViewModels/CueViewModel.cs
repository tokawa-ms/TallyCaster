using System.Diagnostics;
using System.Windows.Media;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

/// <summary>
/// The cue panel, top left (REQ-003 to REQ-005). The preview has its own reader and never changes the program.
/// The preview position and the confirmed start position are separate: only Set or "Start from this position"
/// re-prepares the cue.
/// </summary>
public sealed class CueViewModel : ObservableObject, IDisposable
{
    private static readonly long ScrubHoldTicks = Stopwatch.Frequency * 3 / 10;

    private readonly PlaylistViewModel _playlist;
    private readonly PreviewPlayer? _preview;
    private readonly FrameSurface? _surface;
    private readonly IUiDispatcher _ui;

    private PlayoutSnapshot? _snapshot;
    private MediaAsset? _previewAsset;
    private PlaylistItem? _shownHead;
    private TimeSpan? _shownRequestedIn;
    private long _lastScrub;
    private bool _disposed;

    private string _clipName = string.Empty;
    private string _stateText = string.Empty;
    private CueState _state = CueState.Empty;
    private string _inPointText = string.Empty;
    private string? _inPointErrorText;
    private InPointError _inPointError;
    private double _previewSeconds;
    private double _durationSeconds = 1;
    private string _previewPositionText = TimeFormat.WithMilliseconds(TimeSpan.Zero);
    private bool _isPlaying;
    private string? _previewErrorText;
    private string? _messageText;

    public CueViewModel(
        PlaylistViewModel playlist, PreviewPlayer? preview, FrameSurface? surface, IUiDispatcher ui)
    {
        _playlist = playlist;
        _preview = preview;
        _surface = surface;
        _ui = ui;
        PlayPauseCommand = new RelayCommand(PlayPause, () => HasCue && _preview is not null);
        SetInPointHereCommand = new AsyncRelayCommand(SetInPointHereAsync, CanEditCue);
        ApplyInPointCommand = new AsyncRelayCommand(ApplyInPointAsync, CanEditCue);
        if (_preview is not null)
        {
            _preview.StateChanged += OnPreviewStateChanged;
        }
    }

    public ImageSource? Image => _surface?.Bitmap;

    internal event Action<MediaError>? PreviewFailed;
    internal event Action<InPointError, TimeSpan>? InPointRejected;

    public AsyncRelayCommand TakeCommand => _playlist.SendHeadCommand;

    public RelayCommand PlayPauseCommand { get; }

    public AsyncRelayCommand SetInPointHereCommand { get; }

    public AsyncRelayCommand ApplyInPointCommand { get; }

    public bool HasCue => _previewAsset is not null;

    public string ClipName
    {
        get => _clipName;
        private set => Set(ref _clipName, value);
    }

    public CueState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public string StateText
    {
        get => _stateText;
        private set => Set(ref _stateText, value);
    }

    /// <summary>Direct input of the start position as m:ss.</summary>
    public string InPointText
    {
        get => _inPointText;
        set
        {
            if (Set(ref _inPointText, value ?? string.Empty))
            {
                InPointErrorText = null;
            }
        }
    }

    public string? InPointErrorText
    {
        get => _inPointErrorText;
        private set => Set(ref _inPointErrorText, value);
    }

    /// <summary>Preview slider position in seconds. Setting it from the UI seeks the preview.</summary>
    public double PreviewSeconds
    {
        get => _previewSeconds;
        set
        {
            if (Set(ref _previewSeconds, value) && _previewAsset is not null)
            {
                _lastScrub = Stopwatch.GetTimestamp();
                _preview?.Seek(TimeSpan.FromSeconds(value));
            }
        }
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        private set => Set(ref _durationSeconds, value);
    }

    public string PreviewPositionText
    {
        get => _previewPositionText;
        private set => Set(ref _previewPositionText, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (Set(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayPauseText));
            }
        }
    }

    public string PlayPauseText => UiText.Get(_isPlaying ? "Action_Pause" : "Action_Play");

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(PlayPauseText));
        if (InPointErrorText is not null && _previewAsset is not null)
            InPointErrorText = UiText.Describe(_inPointError, _previewAsset.Duration);
        if (PreviewErrorText is not null && _preview?.State is { Error: not MediaError.None } state)
            PreviewErrorText = UiText.Format("Cue_PreviewError", UiText.Describe(state.Error));
        if (MessageText is not null) MessageText = UiText.Get("Cue_Busy");
    }

    public string? PreviewErrorText
    {
        get => _previewErrorText;
        private set => Set(ref _previewErrorText, value);
    }

    /// <summary>Result of the last Take or cue request when it did not succeed.</summary>
    public string? MessageText
    {
        get => _messageText;
        set => Set(ref _messageText, value);
    }

    public void Update(PlayoutSnapshot snapshot)
    {
        _snapshot = snapshot;
        CueStatus cue = snapshot.Cue;
        if (!ReferenceEquals(cue.Asset, _previewAsset) || _playlist.Head != _shownHead)
        {
            _shownHead = _playlist.Head;
            _shownRequestedIn = null;
            MessageText = null;
            InPointErrorText = null;
            _previewAsset = cue.Asset;
            OpenPreview(cue.Asset, cue.RequestedIn);
        }

        if (cue.Asset is not null && cue.RequestedIn != _shownRequestedIn)
        {
            _shownRequestedIn = cue.RequestedIn;
            _inPointText = TimeFormat.MinutesSeconds(cue.RequestedIn);
            OnPropertyChanged(nameof(InPointText));
            InPointErrorText = null;
        }
        else if (cue.Asset is null)
        {
            _shownRequestedIn = null;
            InPointText = string.Empty;
        }

        State = cue.State;
        ClipName = cue.Asset?.Name ?? string.Empty;
        StateText = cue.State switch
        {
            CueState.Preparing => UiText.Format("Cue_Preparing", TimeFormat.WithMilliseconds(cue.RequestedIn)),
            CueState.Ready => UiText.Format("Cue_Ready", TimeFormat.WithMilliseconds(cue.EffectiveIn ?? cue.RequestedIn)),
            CueState.Invalid => UiText.Format("Cue_Invalid", UiText.Describe(cue.Error)),
            _ => string.Empty,
        };

        NotifyCommands();
    }

    /// <summary>Re-evaluates the private preview controls.</summary>
    private void NotifyCommands()
    {
        PlayPauseCommand.NotifyCanExecuteChanged();
        SetInPointHereCommand.NotifyCanExecuteChanged();
        ApplyInPointCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Called by the UI timer: draws the latest preview frame and follows the preview position.</summary>
    public void Tick()
    {
        _surface?.Update();
        if (_preview is null || _previewAsset is null)
        {
            return;
        }

        TimeSpan position = _preview.Position;
        PreviewPositionText = TimeFormat.WithMilliseconds(position);
        if (Stopwatch.GetTimestamp() - _lastScrub > ScrubHoldTicks)
        {
            // Follow playback without seeking: assign the field and notify, bypassing the setter.
            if (Math.Abs(_previewSeconds - position.TotalSeconds) > 0.0005)
            {
                _previewSeconds = position.TotalSeconds;
                OnPropertyChanged(nameof(PreviewSeconds));
            }
        }
    }

    private void SeekPreview(TimeSpan position)
    {
        if (_previewAsset is not null)
        {
            _preview?.Seek(position);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_preview is not null)
        {
            _preview.StateChanged -= OnPreviewStateChanged;
            _preview.Dispose();
        }
    }

    private bool CanEditCue() => HasCue && _snapshot?.CanEditCue != false;

    private void OpenPreview(MediaAsset? asset, TimeSpan position)
    {
        PreviewErrorText = null;
        IsPlaying = false;
        // With no clip the disabled slider keeps a nonzero range so its thumb rests at the start.
        DurationSeconds = asset?.Duration.TotalSeconds ?? 1;
        _previewSeconds = asset is null ? 0 : position.TotalSeconds;
        OnPropertyChanged(nameof(PreviewSeconds));
        OnPropertyChanged(nameof(HasCue));
        PreviewPositionText = TimeFormat.WithMilliseconds(asset is null ? TimeSpan.Zero : position);
        if (_preview is null || _disposed)
        {
            return;
        }

        if (asset is null)
        {
            _preview.Close();
        }
        else
        {
            _preview.Open(asset, position);
        }
    }

    private void PlayPause()
    {
        if (_preview is null)
        {
            return;
        }

        if (_preview.State.IsPlaying)
        {
            _preview.Pause();
        }
        else
        {
            _preview.Play();
        }
    }

    private void OnPreviewStateChanged(object? sender, EventArgs e)
    {
        PreviewState state = _preview!.State;
        _ui.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (state.Error != MediaError.None)
            {
                PreviewFailed?.Invoke(state.Error);
            }

            if (ReferenceEquals(state.Asset, _previewAsset) && ReferenceEquals(state, _preview.State))
            {
                IsPlaying = state.IsPlaying;
                PreviewErrorText = state.Error == MediaError.None ? null : UiText.Format("Cue_PreviewError", UiText.Describe(state.Error));
            }
        });
    }

    private async Task SetInPointHereAsync()
    {
        if (_preview is null || _previewAsset is not { } asset)
        {
            return;
        }

        await RequestInPointAsync(asset, _preview.Position);
    }

    private async Task ApplyInPointAsync()
    {
        if (_previewAsset is not { } asset)
        {
            return;
        }

        InPointError error = InPoint.TryParse(_inPointText, out TimeSpan value);
        if (error != InPointError.None)
        {
            RejectInPoint(error, asset.Duration);
            return;
        }

        if (await RequestInPointAsync(asset, value))
        {
            SeekPreview(value);
        }
    }

    private async Task<bool> RequestInPointAsync(MediaAsset asset, TimeSpan value)
    {
        InPointError validation = InPoint.Validate(value, asset.Duration);
        if (validation != InPointError.None)
        {
            RejectInPoint(validation, asset.Duration);
            return false;
        }

        InPointErrorText = null;
        MessageText = null;
        CueRequestResult result = await _playlist.SetInPointAsync(value);
        switch (result)
        {
            case CueRequestResult.Busy:
                MessageText = UiText.Get("Cue_Busy");
                return false;
            case CueRequestResult.InvalidInPoint:
                RejectInPoint(InPointError.AtOrBeyondEnd, asset.Duration);
                return false;
            default:
                return result == CueRequestResult.Ready;
        }
    }

    private void RejectInPoint(InPointError error, TimeSpan duration)
    {
        _inPointError = error;
        InPointErrorText = UiText.Describe(error, duration);
        InPointRejected?.Invoke(error, duration);
    }
}
