using System.Collections.ObjectModel;
using System.Globalization;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

/// <summary>A row in the media pool. The file is referenced in place, never copied (REQ-002).</summary>
public sealed class MediaItemViewModel : ObservableObject
{
    private MediaAsset? _asset;
    private bool _isChecking = true;
    private string _statusText = UiText.Get("Pool_Checking");

    public MediaItemViewModel(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
    }

    public string Path { get; }

    public string Name { get; }

    public MediaAsset? Asset
    {
        get => _asset;
        private set => Set(ref _asset, value);
    }

    public bool IsChecking
    {
        get => _isChecking;
        private set => Set(ref _isChecking, value);
    }

    public bool IsAvailable => _asset is not null;

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string DurationText => _asset is null ? string.Empty : TimeFormat.MinutesSeconds(_asset.Duration);

    public string VideoText => _asset is not { Video: var v }
        ? string.Empty
        : UiText.Format(
            "Pool_VideoFormat",
            v.Width,
            v.Height,
            v.FrameRate.ToString("0.##", CultureInfo.CurrentCulture),
            v.Codec,
            v.Profile);

    public string AudioText => _asset switch
    {
        null => string.Empty,
        { Audio: { } a } => UiText.Format(
            "Pool_AudioFormat", a.Codec, (a.SampleRate / 1000.0).ToString("0.#", CultureInfo.CurrentCulture), a.Channels),
        _ => UiText.Get("Pool_NoAudio"),
    };

    public void Complete(RegistrationResult result)
    {
        Asset = result.Asset;
        IsChecking = false;
        StatusText = result.Asset is not null
            ? UiText.Get("Pool_Available")
            : UiText.Format("Pool_Unavailable", UiText.Describe(result.Error));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(VideoText));
        OnPropertyChanged(nameof(AudioText));
    }
}

/// <summary>
/// The media pool, bottom of the dashboard (REQ-002). Files are checked in the background; a file that cannot be
/// used stays in the list with the reason so the operator sees why.
/// </summary>
public sealed class MediaPoolViewModel : ObservableObject
{
    private readonly Func<string, Task<RegistrationResult>> _register;
    private readonly IUserPrompt _prompt;
    private readonly Func<MediaAsset, Task> _cue;
    private MediaItemViewModel? _selected;

    public MediaPoolViewModel(Func<string, Task<RegistrationResult>> register, IUserPrompt prompt, Func<MediaAsset, Task> cue)
    {
        _register = register;
        _prompt = prompt;
        _cue = cue;
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
        AddFilesCommand = new AsyncRelayCommand(() => AddAsync(_prompt.PickMediaFiles()));
        RemoveCommand = new RelayCommand(Remove, () => _selected is not null);
        CueCommand = new AsyncRelayCommand(CueSelectedAsync, () => _selected?.Asset is not null);
    }

    public ObservableCollection<MediaItemViewModel> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public AsyncRelayCommand AddFilesCommand { get; }

    public RelayCommand RemoveCommand { get; }

    public AsyncRelayCommand CueCommand { get; }

    public MediaItemViewModel? SelectedItem
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                RemoveCommand.NotifyCanExecuteChanged();
                CueCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Adds files in the given order. A path already in the pool is skipped.</summary>
    public async Task AddAsync(IEnumerable<string> paths)
    {
        List<(MediaItemViewModel Item, Task<RegistrationResult> Task)> pending = [];
        foreach (string path in paths)
        {
            string full;
            try
            {
                full = System.IO.Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
            {
                continue;
            }

            if (Items.Any(i => string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            MediaItemViewModel item = new(full);
            Items.Add(item);
            pending.Add((item, _register(full)));
        }

        if (pending.Count > 0 && SelectedItem is null)
        {
            SelectedItem = pending[0].Item;
        }

        foreach ((MediaItemViewModel item, Task<RegistrationResult> task) in pending)
        {
            RegistrationResult result;
            try
            {
                result = await task;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new RegistrationResult(item.Path, null, MediaError.Unknown);
            }

            item.Complete(result);
            if (ReferenceEquals(item, _selected))
            {
                CueCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Cues <paramref name="item"/> (double-click or the Cue button).</summary>
    public Task CueAsync(MediaItemViewModel? item) =>
        item?.Asset is { } asset ? _cue(asset) : Task.CompletedTask;

    private Task CueSelectedAsync() => CueAsync(_selected);

    private void Remove()
    {
        if (_selected is not { } item)
        {
            return;
        }

        int index = Items.IndexOf(item);
        Items.Remove(item);
        SelectedItem = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
    }
}
