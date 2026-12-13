using LemonNeo.Application.Library;
using LemonNeo.Core.Library;

namespace LemonNeo.Desktop.ViewModels.Library;

public enum TrackSort { Manual, Newest, Oldest, Title, Artist, Album, Duration }

internal static class TrackSorting
{
    public static IEnumerable<PlaylistItem> Order(Playlist playlist, TrackSort sort)
    {
        // Equal keys keep the owner's order, including repeated tracks.
        var entries = playlist.Items.OrderBy(i => FractionalPlaylistOrderingService.Parse(i.SortKey))
            .ThenBy(i => i.Id);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        return sort switch
        {
            TrackSort.Newest => entries.OrderByDescending(i => i.AddedAt),
            TrackSort.Oldest => entries.OrderBy(i => i.AddedAt),
            TrackSort.Title => entries.OrderBy(i => i.Track.Title, comparer),
            TrackSort.Artist => entries.OrderBy(i => i.Track.Artists.FirstOrDefault()?.Name ?? "", comparer),
            TrackSort.Album => entries.OrderBy(i => i.Track.Album?.Title ?? "", comparer),
            TrackSort.Duration => entries.OrderBy(i => i.Track.Duration ?? TimeSpan.MaxValue),
            _ => entries
        };
    }
}
