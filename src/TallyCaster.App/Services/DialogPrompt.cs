using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TallyCaster.App.Localization;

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
