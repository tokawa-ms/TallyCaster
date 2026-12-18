using System.ComponentModel;
using TallyCaster.App.Localization;
using TallyCaster.App.Mvvm;
using TallyCaster.App.Services;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.ViewModels;

/// <summary>Session-only operator diagnostics. Never append raw exceptions, paths, stages or destinations.</summary>
public sealed class LogsViewModel : ObservableObject
{
    internal const int Capacity = 300;
    private readonly Queue<string> _lines = new(Capacity);
    private readonly Lock _gate = new();
    private long? _invalidCueRevision;
    private long? _readFailureGeneration;
    private OutputError? _outputFault;

    public string Text
    {
        get
        {
            lock (_gate)
            {
                return string.Join(Environment.NewLine, _lines);
            }
        }
    }

    // The panel includes the file name. Only the translated failure category belongs in the log.
    internal void PlaylistFailed(PlaylistIssue issue, string? reason) => AppendError(issue switch
    {
        PlaylistIssue.Load => UiText.Get("Playlist_LoadError"),
        PlaylistIssue.Save => UiText.Get("Playlist_SaveError"),
        PlaylistIssue.Prepare => UiText.Format("Log_PlaylistPrepareFailed", reason),
        _ => throw new ArgumentOutOfRangeException(nameof(issue)),
    });

    internal void EngineFailed(EngineHealth health) => AppendError(UiText.Format("Engine_Blocked", UiText.Describe(health)));

    internal void RegistrationFailed(MediaError error) => AppendError(UiText.Format("Log_RegistrationFailed", UiText.Describe(error)));

    internal void PreviewFailed(MediaError error) => AppendError(UiText.Format("Cue_PreviewError", UiText.Describe(error)));

    internal void InPointRejected(InPointError error, TimeSpan duration) => Warning(UiText.Describe(error, duration));

    internal void UnexpectedFailure() => AppendError(UiText.Get("Log_Unexpected"));

    internal void SettingsInvalid(IngestTargetError error) => AppendError(UiText.Format("Log_SettingsInvalid", UiText.Describe(error)));

    internal void SettingsSaveFailed() => AppendError(UiText.Get("Settings_SaveFailed"));

    internal void PlaintextApplied() => Warning(UiText.Get("Settings_PlaintextApplied"));

    internal void ScheduleCancelled(string notice) => Warning(notice);

    internal void KeepAwakeUnavailable() => Warning(UiText.Get("Log_KeepAwakeUnavailable"));

    internal void OnProgramChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ProgramMonitorViewModel program)
        {
            return;
        }

        if (e.PropertyName == nameof(program.IsAboveTarget) && program.IsAboveTarget)
        {
            Warning($"{UiText.Get("Program_AboveTarget")} {program.DetailText}");
        }
        else if (e.PropertyName == nameof(program.TransportErrorText) && program.TransportErrorText is { } message)
        {
            // The transport view model formats only localized operation captions and typed failure codes.
            AppendError(message);
        }
    }

    // Observe the event on the thread that raised it. Reading Snapshot later on the UI dispatcher can
    // collapse a failed attempt, its retry, and a second identical failure into just the final snapshot.
    internal void ObservePlayout(PlayoutController controller, IUiDispatcher ui)
    {
        bool changed = false;
        lock (_gate)
        {
            PlayoutSnapshot snapshot = controller.Snapshot;
            long? invalid = snapshot.Cue.State == CueState.Invalid ? snapshot.Cue.Revision : null;
            long? read = snapshot is { State: ProgramState.Holding, HoldReason.Kind: ProgramEventKind.ReadFailed }
                ? snapshot.HoldReason.Generation : null;
            OutputError? fault = snapshot.State == ProgramState.Faulted ? snapshot.Fault : null;

            if (invalid is not null && invalid != _invalidCueRevision)
            {
                AppendLocked("Log_Error", UiText.Format("Log_CueFailed", UiText.Describe(snapshot.Cue.Error)));
                changed = true;
            }

            if (read is not null && read != _readFailureGeneration)
            {
                MediaError reason = snapshot.HoldReason!.MediaError;
                AppendLocked("Log_Error", UiText.Format("Log_ReadFailed", UiText.Describe(reason == MediaError.None ? MediaError.ReadFailed : reason)));
                changed = true;
            }

            if (fault is { } reasonCode && fault != _outputFault)
            {
                AppendLocked("Log_Error", UiText.Format("Status_Faulted", UiText.Describe(reasonCode)));
                changed = true;
            }

            (_invalidCueRevision, _readFailureGeneration, _outputFault) = (invalid, read, fault);
        }

        if (changed)
        {
            ui.Post(NotifyText);
        }
    }

    private void AppendError(string message) => Append("Log_Error", message);

    private void Warning(string message) => Append("Log_Warning", message);

    private void Append(string severityKey, string message)
    {
        lock (_gate)
        {
            AppendLocked(severityKey, message);
        }

        NotifyText();
    }

    private void AppendLocked(string severityKey, string message)
    {
        if (_lines.Count == Capacity)
        {
            _lines.Dequeue();
        }

        _lines.Enqueue($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {UiText.Get(severityKey)}: {message}");
    }

    private void NotifyText() => OnPropertyChanged(nameof(Text));
}
