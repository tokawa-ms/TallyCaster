using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TallyCaster.App.ViewModels;

namespace TallyCaster.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private MediaPoolViewModel? Pool => (DataContext as MainViewModel)?.Pool;

    private void OnPoolDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnPoolDrop(object sender, DragEventArgs e)
    {
        if (Pool is { } pool && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            await pool.AddAsync(paths);
        }
    }

    private async void OnPoolDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Pool is { } pool
            && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(PoolList, source) is ListViewItem { DataContext: MediaItemViewModel item })
        {
            await pool.CueAsync(item);
        }
    }
}
