using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Library;

/// <summary>Shared counting rules for the welcome page and the library tools.</summary>
internal sealed record LibraryStatistics(int PlaylistCount, int EntryCount, IReadOnlyCollection<Track> Unique,
    TimeSpan? KnownDuration)
{
    public string DurationText => KnownDuration is { } duration ? TrackRow.FormatTime(duration) : "—";

    public IEnumerable<(string Name, int Count, Track[] Tracks)> Artists() => Unique
        .SelectMany(track => track.Artists, (track, artist) => (Track: track, Artist: artist))
        .Where(x => !string.IsNullOrWhiteSpace(x.Artist.Name))
        .GroupBy(x => x.Artist.Name.Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(g =>
        {
            var tracks = g.Select(x => x.Track).DistinctBy(t => t.Id).ToArray();
            return (Name: g.Key, Count: tracks.Length, Tracks: tracks);
        })
        .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(g => g.Name, StringComparer.Ordinal);

    public IEnumerable<Track> ByArtist(string name) => Unique.Where(track => track.Artists.Any(artist =>
        string.Equals(artist.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)));

    public IEnumerable<(string Provider, int Count)> Sources() => Unique
        .GroupBy(t => t.Id.ProviderId)
        .Select(g => (Provider: g.Key, Count: g.Count()))
        .OrderByDescending(g => g.Count).ThenBy(g => g.Provider, StringComparer.Ordinal);

    public bool HasPlayChanges(IReadOnlyDictionary<MusicItemId, int> previous,
        IReadOnlyDictionary<MusicItemId, int> current) =>
        Unique.Any(track => previous.GetValueOrDefault(track.Id) != current.GetValueOrDefault(track.Id));

    public IEnumerable<(Track Track, int Count)> TopPlayed(
        IReadOnlyDictionary<MusicItemId, int> counts) =>
        Unique
            .Where(t => counts.TryGetValue(t.Id, out var c) && c > 0)
            .Select(t => (Track: t, Count: counts[t.Id]))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Track.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Track.Id.ProviderId, StringComparer.Ordinal)
            .ThenBy(x => x.Track.Id.RemoteId, StringComparer.Ordinal);

    public static LibraryStatistics Calculate(IReadOnlyCollection<Playlist> playlists)
    {
        var entries = 0;
        var unique = new Dictionary<MusicItemId, Track>();
        foreach (var playlist in playlists)
        {
            entries += playlist.Items.Count;
            foreach (var item in playlist.Items)
            {
                var track = item.Track;
                if (!unique.TryGetValue(track.Id, out var saved) || saved.Duration is null && track.Duration is not null)
                    unique[track.Id] = track;
            }
        }

        TimeSpan? total = null;
        foreach (var track in unique.Values)
            if (track.Duration is { } duration) total = (total ?? TimeSpan.Zero) + duration;
        return new(playlists.Count, entries, unique.Values, total);
    }
}
