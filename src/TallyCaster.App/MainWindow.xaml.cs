using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TallyCaster.App.ViewModels;

namespace TallyCaster.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private MainViewModel? _viewModel;
    private bool _shuttingDown;
    private bool _canClose;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => _viewModel?.Tick();
    }

    public void Attach(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        _timer.Start();
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.SelectionLength == 0 && box.VerticalOffset >= box.ExtentHeight - box.ViewportHeight - 1)
        {
            box.ScrollToEnd();
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_canClose || _viewModel is null)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_shuttingDown || !_viewModel.ConfirmClose())
        {
            return;
        }

        // Stop on the orderly path (FLV trailer, RTMP close) before the window goes away (REQ-007).
        _shuttingDown = true;
        IsEnabled = false;
        try
        {
            await _viewModel.DisposeAsync();
        }
        finally
        {
            _timer.Stop();
            _canClose = true;
            // DisposeAsync can finish synchronously when idle; WPF rejects Close() while Closing is still running.
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}
