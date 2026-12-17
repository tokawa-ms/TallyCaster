using System.IO;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;

namespace TallyCaster.App.ViewModels;

/// <summary>A bitrate in a drop-down. The label carries the regional digit grouping and the default marker.</summary>
public sealed class BitrateChoice(int kbps, bool isDefault) : ObservableObject
{
    public int Kbps { get; } = kbps;
    public bool IsDefault { get; } = isDefault;
    public string Label => IsDefault ? UiText.Format("Settings_DefaultChoice", UiText.Kbps(Kbps)) : UiText.Kbps(Kbps);

    internal void RefreshLanguage() => OnPropertyChanged(nameof(Label));

    public override string ToString() => Label;
}

/// <summary>
/// The Streaming settings tab: destination (REQ-001) and output quality (REQ-009). Apply only validates; nothing
/// is sent until Take. The URL and key stay in memory (SEC-001).
/// </summary>
public sealed class StreamingSettingsViewModel : ObservableObject
{
    private readonly PlayoutController _controller;
    private readonly SettingsStore _store;
    private readonly IUserPrompt _prompt;

    private string _serverUrl = string.Empty;
    private string _streamKey = string.Empty;
    private IngestTarget? _applied;
    private string _appliedUrlText = string.Empty;
    private string _appliedKeyText = string.Empty;
    private IngestTargetError _error;
    private string _uiLanguage;
    private string? _saveErrorText;
    private bool _canEdit = true;
    private BitrateChoice _video;
    private BitrateChoice _audio;
    private string? _stillErrorText;

    public StreamingSettingsViewModel(PlayoutController controller, SettingsStore store, IUserPrompt prompt,
        string? stillImagePath = null, string? uiLanguage = null)
    {
        _uiLanguage = uiLanguage ?? SettingsStore.DefaultUiLanguage;
        _controller = controller;
        _store = store;
        _prompt = prompt;
        VideoChoices = [.. OutputQuality.VideoChoices.Select(v => new BitrateChoice(v, v == OutputQuality.DefaultVideoKbps))];
        AudioChoices = [.. OutputQuality.AudioChoices.Select(v => new BitrateChoice(v, v == OutputQuality.DefaultAudioKbps))];
        OutputQuality quality = controller.Snapshot.Quality;
        _video = VideoChoices.First(c => c.Kbps == quality.VideoKbps);
        _audio = AudioChoices.First(c => c.Kbps == quality.AudioKbps);
        ApplyCommand = new RelayCommand(Apply, () => _canEdit);
        SelectStillCommand = new RelayCommand(SelectStill, () => CanEdit);
        StillImagePath = stillImagePath;
        if (stillImagePath is not null) LoadStill(stillImagePath);
    }

    internal event Action<IngestTargetError>? ValidationFailed;
    internal event Action? SaveFailed;
    internal event Action? PlaintextApplied;
    internal event Action<string>? LanguageChanged;

    public string UiLanguage
    {
        get => _uiLanguage;
        set
        {
            if (value is not ("ja" or "en")) throw new ArgumentOutOfRangeException(nameof(value));
            if (!Set(ref _uiLanguage, value)) return;
            LanguageChanged?.Invoke(value);
            SaveSettings(languageChanged: true);
        }
    }

    internal void RefreshLanguage()
    {
        foreach (var choice in VideoChoices) choice.RefreshLanguage();
        foreach (var choice in AudioChoices) choice.RefreshLanguage();
        OnPropertyChanged(nameof(UplinkText));
        OnPropertyChanged(nameof(AppliedText));
        OnPropertyChanged(nameof(LockedText));
        OnPropertyChanged(nameof(ErrorText));
        if (StillErrorText is not null) StillErrorText = UiText.Get("Still_LoadFailed");
    }

    public IReadOnlyList<BitrateChoice> VideoChoices { get; }

    public IReadOnlyList<BitrateChoice> AudioChoices { get; }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand SelectStillCommand { get; }
    public string? StillImagePath { get; private set; }
    internal ProgramStill? Still { get; private set; }
    public string? StillErrorText { get => _stillErrorText; private set => Set(ref _stillErrorText, value); }

    private void SelectStill()
    {
        if (_prompt.PickStillImage() is not { } path || !LoadStill(path)) return;
        StillImagePath = path;
        OnPropertyChanged(nameof(StillImagePath));
        SaveSettings();
    }

    private bool LoadStill(string path)
    {
        try
        {
            Still = StillImageLoader.Load(path);
            StillErrorText = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
            NotSupportedException or InvalidDataException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            StillErrorText = UiText.Get("Still_LoadFailed");
            return false;
        }
    }

    public string ServerUrl
    {
        get => _serverUrl;
        set
        {
            if (Set(ref _serverUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsEdited));
            }
        }
    }

    /// <summary>The destination used by the next Take, or null.</summary>
    public IngestTarget? AppliedTarget => _applied;

    public bool IsApplied => _applied is not null;

    public string AppliedText => _applied is null
        ? UiText.Get("Settings_NotApplied")
        : UiText.Format("Settings_Applied", _applied.ToString());

    public bool IsPlaintextApplied => _applied?.IsPlaintext == true;

    /// <summary>True when the text boxes differ from what was applied.</summary>
    public bool IsEdited => _applied is not null
        && (!string.Equals(_serverUrl, _appliedUrlText, StringComparison.Ordinal)
            || !string.Equals(_streamKey, _appliedKeyText, StringComparison.Ordinal));

    public string? ErrorText => _error == IngestTargetError.None ? null : UiText.Describe(_error);

    public string? SaveErrorText
    {
        get => _saveErrorText;
        private set => Set(ref _saveErrorText, value);
    }

    public bool CanEdit
    {
        get => _canEdit;
        private set
        {
            if (Set(ref _canEdit, value))
            {
                OnPropertyChanged(nameof(LockedText));
                ApplyCommand.NotifyCanExecuteChanged();
                SelectStillCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Why the settings are disabled, shown while connecting or streaming (REQ-009).</summary>
    public string? LockedText => _canEdit ? null : UiText.Get("Settings_Locked");

    public BitrateChoice SelectedVideo
    {
        get => _video;
        set => ChangeQuality(value ?? _video, _audio);
    }

    public BitrateChoice SelectedAudio
    {
        get => _audio;
        set => ChangeQuality(_video, value ?? _audio);
    }

    public OutputQuality Quality => new(_video.Kbps, _audio.Kbps);

    public string UplinkText => UiText.Format("Settings_Uplink", UiText.Kbps(Quality.RecommendedUplinkKbps));

    /// <summary>The key comes from a PasswordBox, which cannot be bound; it is never exposed for reading.</summary>
    public void SetStreamKey(string? key)
    {
        _streamKey = key ?? string.Empty;
        OnPropertyChanged(nameof(IsEdited));
    }

    public void Update(PlayoutSnapshot snapshot)
    {
        CanEdit = snapshot.CanEditSettings;
        if (snapshot.Quality != Quality)
        {
            _video = VideoChoices.First(c => c.Kbps == snapshot.Quality.VideoKbps);
            _audio = AudioChoices.First(c => c.Kbps == snapshot.Quality.AudioKbps);
            OnQualityChanged();
        }
    }

    private void Apply()
    {
        IngestTargetError error = IngestTarget.TryCreate(_serverUrl, _streamKey, out IngestTarget? target);
        if (error != IngestTargetError.None || target is null)
        {
            Set(ref _error, error, nameof(ErrorText));
            ValidationFailed?.Invoke(error);
            Commit(null);
            return;
        }

        if (target.IsPlaintext && !_prompt.Confirm(UiText.Format("Confirm_Plaintext", target.ToString())))
        {
            return;
        }

        if (Commit(target))
        {
            Set(ref _error, IngestTargetError.None, nameof(ErrorText));
            if (target.IsPlaintext)
            {
                PlaintextApplied?.Invoke();
            }
        }
    }

    // The controller raises Changed synchronously, and the main view model reads AppliedTarget while handling it,
    // so the new target is recorded before the call and rolled back if the controller refuses it.
    private bool Commit(IngestTarget? target)
    {
        (IngestTarget? applied, string url, string key) previous = (_applied, _appliedUrlText, _appliedKeyText);
        SetApplied(target, _serverUrl, _streamKey);
        if (_controller.TryApplySettings(target, Quality))
        {
            return true;
        }

        SetApplied(previous.applied, previous.url, previous.key);
        return false;
    }

    private void SetApplied(IngestTarget? target, string url, string key)
    {
        _applied = target;
        _appliedUrlText = target is null ? string.Empty : url;
        _appliedKeyText = target is null ? string.Empty : key;
        OnPropertyChanged(nameof(AppliedTarget));
        OnPropertyChanged(nameof(IsApplied));
        OnPropertyChanged(nameof(AppliedText));
        OnPropertyChanged(nameof(IsPlaintextApplied));
        OnPropertyChanged(nameof(IsEdited));
    }

    private void ChangeQuality(BitrateChoice video, BitrateChoice audio)
    {
        if (video == _video && audio == _audio)
        {
            return;
        }

        OutputQuality quality = new(video.Kbps, audio.Kbps);
        if (!_controller.TryApplySettings(_applied, quality))
        {
            // Locked while connecting or streaming: put the drop-downs back to the values in use.
            OnQualityChanged();
            return;
        }

        _video = video;
        _audio = audio;
        SaveSettings();
        OnQualityChanged();
    }

    private void SaveSettings(bool languageChanged = false)
    {
        try
        {
            // Saving a bitrate or still image must not turn the OS default into a language preference.
            if (languageChanged) _store.Save(Quality, StillImagePath, UiLanguage);
            else _store.Save(Quality, StillImagePath);
            SaveErrorText = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveErrorText = UiText.Get("Settings_SaveFailed");
            SaveFailed?.Invoke();
        }
    }

    private void OnQualityChanged()
    {
        OnPropertyChanged(nameof(SelectedVideo));
        OnPropertyChanged(nameof(SelectedAudio));
        OnPropertyChanged(nameof(Quality));
        OnPropertyChanged(nameof(UplinkText));
    }
}
