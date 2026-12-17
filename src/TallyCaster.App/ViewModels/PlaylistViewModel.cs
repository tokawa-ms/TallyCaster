using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

internal enum PlaylistIssue { Load, Save, Prepare }

public sealed class PlaylistItem(PlaylistEntry entry, MediaAsset? asset = null) : ObservableObject
{
    public PlaylistEntry Entry { get; private set; } = entry;
    internal MediaAsset? Asset { get; set; } = asset;
    public string Name => Path.GetFileName(Entry.Path);
    public string StartText => TimeFormat.WithMilliseconds(Entry.InPoint);
    /// <summary>The frame at this occurrence's own start position.</summary>
    public ThumbnailRequest Thumbnail => new(Entry.Path, Asset, Entry.InPoint);

    internal void SetStart(TimeSpan start)
    {
        Entry = Entry with { InPoint = start };
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(Thumbnail));
    }
}

/// <summary>The head owns the controller's single prepared cue. Both Take buttons and automatic
/// advancement consume that same cue, and only after the first packet is written.</summary>
public sealed class PlaylistViewModel : ObservableObject, IDisposable
{
    private readonly PlayoutController _controller;
    private readonly PlaylistStore _store;
    private readonly Func<string, Task<RegistrationResult>> _register;
    private readonly Func<bool> _canSend;
    private readonly Action<PlaylistIssue, string?> _report;
    private readonly IUserPrompt _prompt;
    private readonly ObservableCollection<PlaylistItem> _items = [];
    private PlaylistItem? _selected;
    private PlaylistItem? _previewHead;
    private long _headVersion;
    private ProgramEvent? _handledEnd;
    private bool _taking;
    private bool _autoAdvance = true;
    private bool _disposed;
    private Func<string>? _message;

    internal PlaylistViewModel(PlayoutController controller, PlaylistStore store,
        Func<string, Task<RegistrationResult>> register, Func<bool> canSend, Action<PlaylistIssue, string?> report,
        IUserPrompt prompt)
    {
        _controller = controller;
        _store = store;
        _register = register;
        _canSend = canSend;
        _report = report;
        _prompt = prompt;
        Items = new(_items);
        RemoveCommand = new(() => EditSelection(0), () => CanEdit && Selected is not null);
        UpCommand = new(() => EditSelection(-1), () => CanEdit && Selected is not null && _items.IndexOf(Selected) > 0);
        DownCommand = new(() => EditSelection(1), () => CanEdit && Selected is not null && _items.IndexOf(Selected) < _items.Count - 1);
        SendHeadCommand = new(() => SendAsync(_controller.Snapshot), () => CanSend(_controller.Snapshot));
        try
        {
            foreach (var entry in _store.Load()) _items.Add(new(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SetMessage(() => UiText.Get("Playlist_LoadError"));
            _report(PlaylistIssue.Load, null);
        }
    }

    public ReadOnlyObservableCollection<PlaylistItem> Items { get; }
    public bool IsEmpty => _items.Count == 0;
    public RelayCommand RemoveCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
    public AsyncRelayCommand SendHeadCommand { get; }
    public string? Message => _message?.Invoke();
    private void SetMessage(Func<string>? message) => Set(ref _message, message, nameof(Message));
    internal void RefreshLanguage() => OnPropertyChanged(nameof(Message));
    internal PlaylistItem? Head => _items.FirstOrDefault();
    internal bool CanEdit => !_disposed && !_taking && _controller.Snapshot.CanEditCue;

    public PlaylistItem? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) NotifyCommands(); }
    }

    public bool AutoAdvance
    {
        get => _autoAdvance;
        set
        {
            if (!Set(ref _autoAdvance, value)) return;
            // Arming while already holding must not replay an EOF awaiting UI dispatch.
            if (_controller.Snapshot is { State: ProgramState.Holding } s) _handledEnd = s.HoldReason;
            Update();
        }
    }

    internal Task ReplaceAsync(IEnumerable<PlaylistEntry> entries)
    {
        _items.Clear();
        foreach (var entry in entries) _items.Add(new(entry));
        Selected = Head;
        SetMessage(null);
        _handledEnd = _controller.Snapshot.HoldReason;
        return QueueChangedAsync();
    }

    internal Task EnqueueAsync(MediaAsset asset, TimeSpan start, bool atFront = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (atFront && !CanEdit)
        {
            SetMessage(() => UiText.Get("Cue_Busy"));
            return Task.CompletedTask;
        }
        if (IsEmpty) _handledEnd = _controller.Snapshot.HoldReason;
        var item = new PlaylistItem(new(asset.Path, start), asset);
        if (atFront) _items.Insert(0, item);
        else _items.Add(item);
        Selected = item;
        return QueueChangedAsync();
    }

    internal async Task EditStartAsync(PlaylistItem item)
    {
        if (!CanEdit || !_items.Contains(item)) return;
        var asset = item.Asset;
        if (asset is null)
        {
            try
            {
                asset = await RegisterEntryAsync(item);
                if (!CanEdit || !_items.Contains(item)) return;
            }
            catch (Exception ex) when (ex is MediaException or OutputException or IOException or UnauthorizedAccessException)
            {
                if (!_disposed && _items.Contains(item)) ReportMediaError(item, ex);
                return;
            }
        }

        var original = item.Entry;
        var start = _prompt.EditStart(item.Name, original.InPoint, asset.Duration);
        // A modal dialog pumps dispatcher events: an automatic take may have consumed this exact row.
        if (start is null || start == original.InPoint || _disposed) return;
        if (!_items.Contains(item) || item.Entry != original)
        {
            SetMessage(() => UiText.Get("Playlist_EntryChanged"));
            return;
        }
        if (!CanEdit)
        {
            SetMessage(() => UiText.Get("Cue_Busy"));
            return;
        }
        var error = InPoint.Validate(start.Value, asset.Duration);
        if (error != InPointError.None)
        {
            SetMessage(() => UiText.Describe(error, asset.Duration));
            return;
        }

        item.Asset ??= asset;
        item.SetStart(start.Value);
        if (item == Head)
        {
            // Reopen both the preview and the prepared cue, including a previously invalid head.
            _previewHead = null;
            await QueueChangedAsync();
        }
        else
        {
            Save();
        }
    }

    internal async Task<CueRequestResult> SetInPointAsync(TimeSpan start)
    {
        if (!CanEdit) return CueRequestResult.Busy;
        if (Head is not { Asset: { } asset } head || !MatchesCue(_controller.Snapshot.Cue)) return CueRequestResult.NoCue;
        if (InPoint.Validate(start, asset.Duration) != InPointError.None) return CueRequestResult.InvalidInPoint;
        // A synchronous preparation can raise Ready (and auto-take) before SetInPointAsync returns.
        head.SetStart(start);
        Save();
        var result = await _controller.SetInPointAsync(start);
        Update();
        return _disposed || Head != head ? CueRequestResult.Superseded : result;
    }

    internal async Task PrepareHeadAsync()
    {
        var head = Head;
        if (_disposed || ReferenceEquals(head, _previewHead)) return;
        long version = ++_headVersion;
        _previewHead = head;
        // Clear even for two occurrences of the same file: each gets a fresh preview at its own start.
        _controller.ClearCue();
        if (head is null) return;
        try
        {
            if (head.Asset is null)
            {
                var asset = await RegisterEntryAsync(head);
                if (_disposed || version != _headVersion) return;
                head.Asset = asset;
            }

            var result = await _controller.PrepareAsync(head.Asset, head.Entry.InPoint);
            if (_disposed || version != _headVersion) return;
            if (result == CueRequestResult.InvalidInPoint) throw new MediaException(MediaError.InPointBeyondEnd);
        }
        catch (Exception ex) when (ex is MediaException or OutputException or IOException or UnauthorizedAccessException)
        {
            if (_disposed || version != _headVersion) return;
            ReportMediaError(head, ex);
            AutoAdvance = false;
        }
    }

    private async Task<MediaAsset> RegisterEntryAsync(PlaylistItem item)
    {
        var result = await _register(item.Entry.Path);
        return result.Asset ?? throw new MediaException(result.Error, result.NativeCode);
    }

    private void ReportMediaError(PlaylistItem item, Exception ex)
    {
        string reasonKey = ex switch
        {
            MediaException media => "MediaError_" + media.Error,
            OutputException output => "OutputError_" + output.Error,
            UnauthorizedAccessException => "MediaError_AccessDenied",
            _ => "MediaError_ReadFailed",
        };
        SetMessage(() => UiText.Format("Playlist_MediaError", item.Name, UiText.Get(reasonKey)));
        _report(PlaylistIssue.Prepare, UiText.Get(reasonKey));
    }

    private bool MatchesCue(CueStatus cue) => Head is { Asset: not null } head &&
        ReferenceEquals(head, _previewHead) && ReferenceEquals(head.Asset, cue.Asset) && head.Entry.InPoint == cue.RequestedIn;

    private bool CanSend(PlayoutSnapshot snapshot) =>
        !_disposed && !_taking && _canSend() && snapshot.CanTake && MatchesCue(snapshot.Cue);

    internal void Update()
    {
        if (_disposed) return;
        var s = _controller.Snapshot;
        if (AutoAdvance && s.Cue.State == CueState.Invalid && MatchesCue(s.Cue))
        {
            AutoAdvance = false;
        }
        if (s is { State: ProgramState.Holding, HoldReason.Kind: ProgramEventKind.EndOfMedia })
        {
            if (!AutoAdvance || IsEmpty)
            {
                _handledEnd = s.HoldReason;
            }
            else if (!ReferenceEquals(_handledEnd, s.HoldReason) && CanSend(s))
            {
                _handledEnd = s.HoldReason;
                _ = SendAsync(s);
            }
        }
        NotifyCommands();
    }

    private async Task SendAsync(PlayoutSnapshot expected)
    {
        if (!CanSend(expected)) return;
        var head = _items[0];
        _taking = true;
        NotifyCommands();
        try
        {
            var result = await _controller.TakeAsync(expected);
            if (result == TakeResult.Taken)
            {
                _items.RemoveAt(0);
                if (Selected == head) Selected = Head;
                _ = QueueChangedAsync();
            }
            else if (result is TakeResult.MediaFailed or TakeResult.OutputFailed)
            {
                SetMessage(() => UiText.Format("Playlist_NotSent", head.Name));
                AutoAdvance = false;
            }
        }
        finally
        {
            _taking = false;
            Update();
        }
    }

    private void EditSelection(int delta)
    {
        if (Selected is not { } item) return;
        int index = _items.IndexOf(item);
        if (delta == 0)
        {
            _items.RemoveAt(index);
            Selected = IsEmpty ? null : _items[Math.Min(index, _items.Count - 1)];
        }
        else
        {
            _items.Move(index, index + delta);
            Selected = item;
        }
        _ = QueueChangedAsync();
    }

    private Task QueueChangedAsync()
    {
        if (Head != _previewHead) SetMessage(null);
        Save();
        OnPropertyChanged(nameof(IsEmpty));
        Task preparation = PrepareHeadAsync();
        Update();
        return preparation;
    }

    private void Save()
    {
        try
        {
            _store.Save(_items.Select(i => i.Entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetMessage(() => UiText.Get("Playlist_SaveError"));
            _report(PlaylistIssue.Save, null);
        }
    }

    private void NotifyCommands()
    {
        RemoveCommand.NotifyCanExecuteChanged();
        UpCommand.NotifyCanExecuteChanged();
        DownCommand.NotifyCanExecuteChanged();
        SendHeadCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _disposed = true;
}
