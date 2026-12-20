using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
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
    private MediaError _error;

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

    /// <summary>Skip the opening second when possible, or use the first frame for short clips.</summary>
    public ThumbnailRequest? Thumbnail => _asset is null ? null :
        new(Path, _asset, _asset.Duration > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);

    public string StatusText => IsChecking ? UiText.Get("Pool_Checking")
        : IsAvailable ? UiText.Get("Pool_Available")
        : UiText.Format("Pool_Unavailable", UiText.Describe(_error));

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
        _error = result.Error;
        IsChecking = false;
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(DurationText));
        RefreshLanguage();
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(StatusText));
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
    private readonly Func<MediaAsset, Task> _enqueue;
    private readonly MediaPoolStore? _store;
    private MediaItemViewModel? _selected;
    private string? _persistenceErrorKey;

    public MediaPoolViewModel(Func<string, Task<RegistrationResult>> register, IUserPrompt prompt, Func<MediaAsset, Task> enqueue,
        MediaPoolStore? store = null)
    {
        _register = register;
        _prompt = prompt;
        _enqueue = enqueue;
        _store = store;
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
        AddFilesCommand = new AsyncRelayCommand(() => AddAsync(_prompt.PickMediaFiles()));
        RemoveCommand = new RelayCommand(Remove, () => _selected is not null);
        EnqueueCommand = new RelayCommand(() => Enqueue(_selected), () => _selected?.Asset is not null);
    }

    public ObservableCollection<MediaItemViewModel> Items { get; } = [];

    internal event Action<MediaError>? RegistrationFailed;

    public bool IsEmpty => Items.Count == 0;
    public string? PersistenceError => _persistenceErrorKey is null ? null : UiText.Get(_persistenceErrorKey);

    internal async Task RestoreAsync()
    {
        if (_store is null) return;
        IReadOnlyList<string> paths;
        try { paths = _store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SetPersistenceError("Pool_LoadError");
            return;
        }
        await AddCoreAsync(paths, save: false);
    }

    internal void RefreshLanguage() => OnPropertyChanged(nameof(PersistenceError));

    private void SetPersistenceError(string? key)
    {
        _persistenceErrorKey = key;
        OnPropertyChanged(nameof(PersistenceError));
    }

    private void Save()
    {
        if (_store is null) return;
        try
        {
            _store.Save(Items.Select(item => item.Path));
            SetPersistenceError(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetPersistenceError("Pool_SaveError");
        }
    }

    public AsyncRelayCommand AddFilesCommand { get; }

    public RelayCommand RemoveCommand { get; }

    public RelayCommand EnqueueCommand { get; }

    public MediaItemViewModel? SelectedItem
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                RemoveCommand.NotifyCanExecuteChanged();
                EnqueueCommand.NotifyCanExecuteChanged();
            }
        }
    }

    internal Task ReplaceAsync(IEnumerable<string> paths)
    {
        SelectedItem = null;
        Items.Clear();
        return AddCoreAsync(paths, save: true, forceSave: true);
    }

    /// <summary>Adds files in the given order. A path already in the pool is skipped.</summary>
    public Task AddAsync(IEnumerable<string> paths) => AddCoreAsync(paths, save: true);

    private async Task AddCoreAsync(IEnumerable<string> paths, bool save, bool forceSave = false)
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
                RegistrationFailed?.Invoke(MediaError.Unknown);
                continue;
            }

            if (Items.Any(i => string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            MediaItemViewModel item = new(full);
            Items.Add(item);
            pending.Add((item, RegisterAsync(full)));
        }

        if (save && (forceSave || pending.Count > 0)) Save();
        if (pending.Count > 0 && SelectedItem is null)
        {
            SelectedItem = pending[0].Item;
        }

        foreach ((MediaItemViewModel item, Task<RegistrationResult> task) in pending)
        {
            RegistrationResult result = await task;
            if (!Items.Contains(item)) continue;
            item.Complete(result);
            if (!item.IsAvailable)
            {
                RegistrationFailed?.Invoke(result.Error);
            }

            if (ReferenceEquals(item, _selected))
            {
                EnqueueCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private async Task<RegistrationResult> RegisterAsync(string path)
    {
        try
        {
            return await _register(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new RegistrationResult(path, null, MediaError.Unknown);
        }
    }

    public void Enqueue(MediaItemViewModel? item)
    {
        if (item?.Asset is { } asset) _ = _enqueue(asset);
    }

    private void Remove()
    {
        if (_selected is not { } item)
        {
            return;
        }

        int index = Items.IndexOf(item);
        Items.Remove(item);
        SelectedItem = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        Save();
    }
}
