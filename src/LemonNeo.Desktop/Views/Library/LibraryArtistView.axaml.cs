using Avalonia.Controls;
using LemonNeo.Desktop.Controls.Shared;

namespace LemonNeo.Desktop.Views.Library;

public sealed partial class LibraryArtistView : UserControl
{
    public LibraryArtistView()
    {
        InitializeComponent();
        TrackListInteraction.Attach(TrackList);
    }
}
