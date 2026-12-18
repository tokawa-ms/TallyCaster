using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TallyCaster.App.Localization;
using TallyCaster.App.Views;

namespace TallyCaster.App.Services;

public sealed class DialogPrompt(Window owner) : IUserPrompt
{
    public bool Confirm(string message) =>
        MessageBox.Show(owner, message, UiText.Get("App_Title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    public IReadOnlyList<string> PickMediaFiles()
    {
        OpenFileDialog dialog = new()
        {
            Title = UiText.Get("FileDialog_Title"),
            Filter = UiText.Get("FileDialog_Filter"),
            Multiselect = true,
            CheckFileExists = true,
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileNames : [];
    }

    public string? PickStillImage()
    {
        OpenFileDialog dialog = new() { Title = UiText.Get("Still_Select"), Filter = UiText.Get("Still_Filter") };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public TimeSpan? EditStart(string name, TimeSpan current, TimeSpan duration)
    {
        var dialog = new EditStartDialog(name, current, duration) { Owner = owner, Language = owner.Language };
        return dialog.ShowDialog() == true ? dialog.Start : null;
    }

    public DateTimeOffset? ScheduleStart(string clip, string destination)
    {
        var dialog = new ScheduleDialog(clip, destination) { Owner = owner, Language = owner.Language };
        return dialog.ShowDialog() == true ? dialog.Start : null;
    }

    public string? PickShowFile(bool save)
    {
        FileDialog dialog = save ? new SaveFileDialog() : new OpenFileDialog { CheckFileExists = true };
        dialog.Title = UiText.Get(save ? "Show_Save" : "Show_Load");
        dialog.Filter = UiText.Get("Show_Filter");
        dialog.DefaultExt = ".json";
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public void ShowError(string message) =>
        MessageBox.Show(owner, message, UiText.Get("App_Title"), MessageBoxButton.OK, MessageBoxImage.Error);
}

public sealed class WpfDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action)
    {
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }
}
