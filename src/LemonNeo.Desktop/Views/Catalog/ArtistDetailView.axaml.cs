using Avalonia.Controls;
using Avalonia.Interactivity;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.Views.Catalog;

public sealed partial class ArtistDetailView : UserControl
{
    private CancellationTokenSource? _lookup;

    public ArtistDetailView()
    {
        InitializeComponent();
        TrackListInteraction.Attach(TrackList);
    }

    private async void OnPlatformsOpened(object? sender, EventArgs args)
    {
        if (DataContext is not CatalogDetailViewModel model) return;
        _lookup?.Cancel();
        using var lookup = _lookup = new CancellationTokenSource();
        try { await model.FindOtherArtistsAsync(lookup.Token); }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(lookup, _lookup)) _lookup = null; }
    }

    private void OnPlatformsClosed(object? sender, EventArgs args) => _lookup?.Cancel();

    private void OnArtistChosen(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: CatalogItem item } || DataContext is not CatalogDetailViewModel model)
            return;
        OtherPlatforms.Flyout?.Hide();
        model.OpenOtherArtistCommand.Execute(item);
    }
}
