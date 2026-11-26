using System.Windows;
using System.Windows.Controls;
using TallyCaster.App.ViewModels;

namespace TallyCaster.App.Views;

public partial class StreamingSettingsView : UserControl
{
    public StreamingSettingsView()
    {
        InitializeComponent();
    }

    // PasswordBox.Password is not a dependency property, so the key is handed over here instead of bound (SEC-001).
    private void OnStreamKeyChanged(object sender, RoutedEventArgs e) =>
        (DataContext as StreamingSettingsViewModel)?.SetStreamKey(StreamKeyBox.Password);
}
