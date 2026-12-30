using Avalonia.Controls;
using Avalonia.VisualTree;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.ViewModels.Catalog;

namespace LemonNeo.Desktop.Views.Catalog;

public sealed partial class ArtistListView : UserControl
{
    public ArtistListView()
    {
        InitializeComponent();
        TrackListInteraction.Attach(TrackList);
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is CatalogDetailViewModel model) model.PropertyChanged += OnSortChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (DataContext is CatalogDetailViewModel model) model.PropertyChanged -= OnSortChanged;
        };
    }

    private void OnSortChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(CatalogDetailViewModel.LatestAlbums)) Albums.ScrollToHome();
        if (args.PropertyName == nameof(CatalogDetailViewModel.LatestTracks))
            TrackList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
    }
}
