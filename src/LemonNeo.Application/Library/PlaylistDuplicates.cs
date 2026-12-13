using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

public enum DuplicateKind { Native, External, Similar }
public enum KeepTrack { Oldest, Newest, Richest }
public sealed record DuplicateTrack(int Index, Track Candidate, Track Existing, DuplicateKind Kind);

public static class PlaylistDuplicates
{
    public static IReadOnlyList<DuplicateTrack> Review(Playlist playlist, KeepTrack keep)
    {
        var entries = playlist.Items.Select((item, index) => (item, index));
        var ordered = keep switch
        {
            KeepTrack.Newest => entries.OrderByDescending(x => x.item.AddedAt),
            KeepTrack.Richest => entries.OrderByDescending(x => Richness(x.item.Track)),
            _ => entries.OrderBy(x => x.item.AddedAt)
        };
        return Find([], ordered.Select(x => (x.index, x.item.Track)));
    }

    public static IReadOnlyList<DuplicateTrack> Incoming(IEnumerable<Track> existing, IEnumerable<Track> incoming)
        => Find(existing, incoming.Select((t, i) => (i, t)));

    private static int Richness(Track t) => t.ExternalIds.Count + (t.Artists.Count > 0 ? 1 : 0)
        + (t.Album is null ? 0 : 1) + (t.Duration is null ? 0 : 1) + (t.ArtworkUri is null ? 0 : 1);

    private static IEnumerable<ExternalMusicId> SongIds(Track t) => t.ExternalIds
        .Select(MusicCacheIdentity.Normalize)
        .Where(id => !string.IsNullOrWhiteSpace(id.Value) &&
                     (id.Kind is "SONG-ID" or "SONG-MID" or "TRACK-ID" || id.Namespace == "ISRC"));

    private static string Normalize(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static (string, string)? Signature(Track t)
    {
        if (t.Duration is null || t.Duration <= TimeSpan.Zero || t.Artists.Count == 0) return null;
        var title = Normalize(t.Title);
        var artist = Normalize(t.Artists[0].Name);
        return title.Length > 0 && artist.Length > 0 ? (title, artist) : null;
    }

    private static List<DuplicateTrack> Find(IEnumerable<Track> existing, IEnumerable<(int Index, Track Track)> incoming)
    {
        Dictionary<MusicItemId, Track> native = [];
        Dictionary<ExternalMusicId, Track> external = [];
        Dictionary<(string, string), List<Track>> similar = [];
        var matches = new List<DuplicateTrack>();
        void Remember(Track t)
        {
            native.TryAdd(t.Id, t);
            foreach (var id in SongIds(t)) external.TryAdd(id, t);
            if (Signature(t) is not { } key) return;
            if (!similar.TryGetValue(key, out var list)) similar[key] = list = [];
            list.Add(t);
        }
        foreach (var track in existing) Remember(track);
        foreach (var (index, t) in incoming)
        {
            if (native.TryGetValue(t.Id, out var exact))
                matches.Add(new(index, t, exact, DuplicateKind.Native));
            else if (SongIds(t).Select(id => external.GetValueOrDefault(id)).FirstOrDefault(x => x != null) is { } shared)
                matches.Add(new(index, t, shared, DuplicateKind.External));
            else if (Signature(t) is { } key && similar.TryGetValue(key, out var group) &&
                     group.FirstOrDefault(x => Math.Abs((x.Duration!.Value - t.Duration!.Value).TotalSeconds) <= 3) is { } near)
                matches.Add(new(index, t, near, DuplicateKind.Similar));
            else
            {
                Remember(t);
                continue;
            }
            // A similar version remains a separate native identity. Later copies of this
            // exact version should be checked even if the first comparison is only a hint.
            native.TryAdd(t.Id, t);
        }
        return matches;
    }
}
