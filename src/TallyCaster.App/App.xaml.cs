using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using TallyCaster.App.Localization;
using TallyCaster.App.Resources;
using TallyCaster.App.Services;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // REQ-008: the UI language follows the Windows display language, read once before any window or view
        // model exists. The regional format (CurrentCulture) is used only for numbers.
        CultureInfo ui = CultureInfo.CurrentUICulture;
        CultureInfo.DefaultThreadCurrentUICulture = ui;
        Strings.Culture = ui;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(ui.IetfLanguageTag)));

        DispatcherUnhandledException += OnUnhandledException;

        MediaEngine engine = new();
        SettingsStore store = new();
        PlayoutController controller = new(engine, store.Load(out string? stillImagePath));
        MainWindow window = new();
        MainViewModel viewModel = new(
            controller, store, new DialogPrompt(window), new WpfDispatcher(Dispatcher), MediaServices.From(engine), stillImagePath);
        window.Attach(viewModel);
        MainWindow = window;
        window.Show();
        _ = viewModel.InitializeAsync();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the window up: a session that is sending runs on its own thread and stays visible on the monitor.
        e.Handled = true;
        (MainWindow?.DataContext as MainViewModel)?.Logs.UnexpectedFailure();
        MessageBox.Show(
            MainWindow,
            UiText.Format("Error_Unexpected", e.Exception.GetType().Name),
            UiText.Get("App_Title"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
