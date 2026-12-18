using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TallyCaster.App.ViewModels;

namespace TallyCaster.App;

public partial class MainWindow : Window
{
    private const double MinStatusWidth = 240;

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

    // On narrow windows the header buttons move to a second row so the status text keeps a readable width.
    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wrap = HeaderGrid.ActualWidth < OuterWidth(HeaderTitle) + OuterWidth(HeaderTally) + OuterWidth(HeaderActions) + MinStatusWidth;
        if (Grid.GetRow(HeaderActions) == (wrap ? 1 : 0))
        {
            return;
        }

        Grid.SetRow(HeaderActions, wrap ? 1 : 0);
        Grid.SetColumn(HeaderActions, wrap ? 0 : 3);
        Grid.SetColumnSpan(HeaderActions, wrap ? 4 : 1);
        HeaderActions.HorizontalAlignment = wrap ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        HeaderActions.Margin = new Thickness(14, wrap ? 8 : 0, 0, 0);
    }

    private static double OuterWidth(FrameworkElement element) => element.ActualWidth + element.Margin.Left + element.Margin.Right;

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
