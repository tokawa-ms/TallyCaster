namespace TallyCaster.App.Services;

/// <summary>Dialogs shown by view models. Replaced by a fake in tests.</summary>
public interface IUserPrompt
{
    /// <summary>Asks a yes/no question. Returns true for yes.</summary>
    bool Confirm(string message);

    /// <summary>Lets the user choose media files. Returns an empty list when cancelled.</summary>
    IReadOnlyList<string> PickMediaFiles();

    string? PickStillImage();

    /// <summary>Edits the selected occurrence's start, returning null on cancel.</summary>
    TimeSpan? EditStart(string name, TimeSpan current, TimeSpan duration);

    /// <summary>Chooses a one-time start for the prepared clip and applied host, or null on cancel.</summary>
    DateTimeOffset? ScheduleStart(string clip, string destination);

    /// <summary>Chooses a JSON file for both lists. Returns null on cancel.</summary>
    string? PickShowFile(bool save);

    /// <summary>Displays a localized operation failure.</summary>
    void ShowError(string message);
}

/// <summary>Runs work on the UI thread. Events from the controller and the preview arrive on other threads.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Runs posted work immediately on the calling thread (tests).</summary>
public sealed class InlineDispatcher : IUiDispatcher
{
    public static InlineDispatcher Instance { get; } = new();

    public void Post(Action action) => action();
}
