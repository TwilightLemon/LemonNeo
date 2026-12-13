using LemonNeo.Core.Library;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Library;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class PlaylistArtworkTests
{
    private static readonly Uri First = new("https://example.org/first.jpg");
    private static readonly Uri Second = new("https://example.org/second.jpg");

    private static PlaylistItem Item(string key, Uri? artwork = null) => new()
    {
        SortKey = key,
        Track = new() { Id = new("test", key), Title = key, ArtworkUri = artwork }
    };

    [Fact]
    public void CustomCoverTakesPriorityAndResolvesRelativeToLibrary()
    {
        var path = $"covers/{new string('a', 64)}.img";
        var playlist = new Playlist
        {
            Name = "Custom", ArtworkUri = new Uri(path, UriKind.Relative), Items = [Item("1", First)]
        };
        var directory = Path.GetTempPath();
        Assert.Equal(new Uri(Path.Combine(directory, path)), PlaylistArtworkFiles.ResolveForDisplay(directory, playlist));
    }

    [Fact]
    public void AutomaticCoverFollowsSavedOrderWithoutChangingPlaylist()
    {
        var playlist = new Playlist
        {
            Name = "Automatic", Items = [Item("10", Second), Item("1"), Item("2", First)]
        };
        Assert.Equal(First, PlaylistArtworkFiles.ResolveForDisplay("", playlist));
        playlist.Items[0].SortKey = "1.5";
        Assert.Equal(Second, PlaylistArtworkFiles.ResolveForDisplay("", playlist));
        Assert.Null(playlist.ArtworkUri);
    }

    [Fact]
    public void DefaultCoverIsUsedWhenNoTrackHasUsableArtwork()
    {
        var playlist = new Playlist { Name = "Empty" };
        Assert.Null(PlaylistArtworkFiles.ResolveForDisplay("", playlist));
        playlist.Items.Add(Item("1"));
        playlist.Items.Add(Item("2", new Uri("missing.jpg", UriKind.Relative)));
        Assert.Null(PlaylistArtworkFiles.ResolveForDisplay("", playlist));
    }

    [Fact]
    public void RemovingCustomCoverPreviewsTrackWithoutSavingItAsCustomArtwork()
    {
        var playlist = new Playlist { Name = "Edit", ArtworkUri = Second, Items = [Item("1", First)] };
        var dialog = new PlaylistDialogViewModel(playlist, artworkUri: Second);
        Assert.Equal(Second, dialog.PreviewArtworkUri);
        dialog.SetArtwork(null);
        Assert.Equal(First, dialog.PreviewArtworkUri);
        Assert.True(dialog.ArtworkChanged);
        Assert.False(dialog.HasArtwork);
        Assert.Null(dialog.ArtworkUri);
    }
}
