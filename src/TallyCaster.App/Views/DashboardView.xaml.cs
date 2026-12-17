using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TallyCaster.App.Localization;
using TallyCaster.App.Services;
using TallyCaster.App.ViewModels;
using TallyCaster.Core;

namespace TallyCaster.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private MediaPoolViewModel? Pool => (DataContext as MainViewModel)?.Pool;

    private async void OnThumbnailLoaded(object sender, RoutedEventArgs e) =>
        await LoadThumbnailAsync((Image)sender);

    private async void OnThumbnailChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Image { IsLoaded: true } image) await LoadThumbnailAsync(image);
    }

    private async Task LoadThumbnailAsync(Image image)
    {
        image.Source = null;
        image.ToolTip = null;
        if (image.DataContext is not ThumbnailRequest request || DataContext is not MainViewModel main) return;
        try
        {
            var bitmap = await main.Thumbnails.GetAsync(request);
            if (request.Equals(image.DataContext)) image.Source = bitmap;
        }
        catch (Exception ex) when (ex is MediaException or OutputException or System.IO.IOException or UnauthorizedAccessException)
        {
            if (request.Equals(image.DataContext))
                image.SetBinding(ToolTipProperty, new LocalizedExtension("Thumbnail_Unavailable"));
        }
    }

    private void OnQueueMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menu.DataContext = (menu.PlacementTarget as ListViewItem)?.DataContext;
        menu.IsEnabled = DataContext is MainViewModel main && main.Playlist.CanEdit;
    }

    private async void OnEditStart(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: PlaylistItem item } && DataContext is MainViewModel main)
            await main.Playlist.EditStartAsync(item);
    }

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

    private void OnPoolDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Pool is { } pool
            && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(PoolList, source) is ListViewItem { DataContext: MediaItemViewModel item })
        {
            pool.Enqueue(item);
        }
    }
}
