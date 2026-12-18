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
    private KeepAwake? _keepAwake;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Hold the request on the UI thread for the whole session so a scheduled start is not missed.
        _keepAwake = new KeepAwake();

        SettingsStore store = new();
        var quality = store.Load(out string? stillImagePath, out string language);
        ApplyLanguage(language);

        DispatcherUnhandledException += OnUnhandledException;

        MediaEngine engine = new();
        PlayoutController controller = new(engine, quality);
        MainWindow window = new() { Language = XmlLanguage.GetLanguage(language) };
        MainViewModel viewModel = new(
            controller, store, new DialogPrompt(window), new WpfDispatcher(Dispatcher), MediaServices.From(engine), stillImagePath, language);
        viewModel.Settings.LanguageChanged += code =>
        {
            ApplyLanguage(code);
            window.Language = XmlLanguage.GetLanguage(code);
            viewModel.RefreshLanguage();
        };
        window.Attach(viewModel);
        MainWindow = window;
        window.Show();
        if (!_keepAwake.IsActive)
        {
            viewModel.Logs.KeepAwakeUnavailable();
        }

        _ = viewModel.InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _keepAwake?.Dispose();
        base.OnExit(e);
    }

    internal static void ApplyLanguage(string language)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = Strings.Culture = culture;
        LocalizedExtension.Refresh();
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
