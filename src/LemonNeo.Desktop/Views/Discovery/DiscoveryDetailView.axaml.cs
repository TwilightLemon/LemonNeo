using Avalonia.Controls;
using LemonNeo.Desktop.Controls.Shared;

namespace LemonNeo.Desktop.Views.Discovery;

public sealed partial class DiscoveryDetailView : UserControl
{
    public DiscoveryDetailView()
    {
        InitializeComponent();
        TrackListInteraction.Attach(TrackList);
    }
}
