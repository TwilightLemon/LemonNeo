using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Library;

/// <summary>Shared counting rules for the welcome page and the library tools.</summary>
internal sealed record LibraryStatistics(int PlaylistCount, int EntryCount, IReadOnlyCollection<Track> Unique,
    TimeSpan? KnownDuration)
{
    public string DurationText => KnownDuration is { } duration ? TrackRow.FormatTime(duration) : "—";

    public IEnumerable<(string Name, int Count)> Artists() => Unique
        .SelectMany(t => t.Artists.Select(a => a.Name.Trim()).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
        .Select(g => (Name: g.Key, Count: g.Count()))
        .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase);

    public IEnumerable<(string Provider, int Count)> Sources() => Unique
        .GroupBy(t => t.Id.ProviderId)
        .Select(g => (Provider: g.Key, Count: g.Count()))
        .OrderByDescending(g => g.Count).ThenBy(g => g.Provider, StringComparer.Ordinal);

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
