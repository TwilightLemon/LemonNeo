using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Desktop.ViewModels.Library;

namespace LemonNeo.Desktop.Views.Library;

public sealed partial class LibraryChartsPanel : UserControl
{
    private LibraryChartsViewModel? _mounted;

    public LibraryChartsPanel()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Mount(DataContext as LibraryChartsViewModel);
        DetachedFromVisualTree += (_, _) => Mount(null);
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) Mount(DataContext as LibraryChartsViewModel);
        };
    }

    private void Mount(LibraryChartsViewModel? charts)
    {
        if (ReferenceEquals(charts, _mounted)) return;
        _mounted?.SetMounted(false);
        _mounted = charts;
        _mounted?.SetMounted(true);
    }

    private void OnPageClick(object? sender, RoutedEventArgs args) =>
        Dispatcher.UIThread.Post(() => RankingHeader.BringIntoView(), DispatcherPriority.Loaded);
}
