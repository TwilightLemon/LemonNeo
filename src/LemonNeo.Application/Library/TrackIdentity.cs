using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

/// <summary>Membership is recording-wide. A match identifies an occurrence, not a command to remove every alias.</summary>
public static class TrackIdentity
{
    public static bool Matches(Track first, Track second) => new Index([first]).Contains(second);

    public static bool Contains(Playlist playlist, Track track) => FindMembers(playlist, track).Count != 0;

    public static IReadOnlyList<PlaylistItem> FindMembers(Playlist playlist, Track track,
        IEditablePlaylistProvider? provider = null)
    {
        var index = new Index([track], provider);
        return playlist.Items.Where(item => index.Contains(item.Track)).ToArray();
    }

    private readonly record struct Key(string Provider, string Value, string Kind);

    /// <summary>Multiple ID kinds may refer to the same member. Keep its actual native ID for alias updates.</summary>
    public sealed class Index
    {
        private readonly Dictionary<Key, List<MusicItemId>> _entries = [];
        private readonly IEditablePlaylistProvider? _provider;

        public Index(IEnumerable<Track> tracks, IEditablePlaylistProvider? provider = null)
        {
            _provider = provider;
            foreach (var track in tracks)
            foreach (var key in Keys(track, provider).Distinct())
            {
                if (!_entries.TryGetValue(key, out var ids)) _entries[key] = ids = [];
                ids.Add(track.Id);
            }
        }

        public bool Contains(Track track) => Keys(track, _provider).Any(_entries.ContainsKey);
        internal IEnumerable<MusicItemId> Find(Track track) => Find(Keys(track, _provider));
        internal IEnumerable<MusicItemId> Find(ExternalMusicIdentity recording) => Find(Keys(recording, _provider));

        private IEnumerable<MusicItemId> Find(IEnumerable<Key> keys) =>
            keys.SelectMany(key => _entries.GetValueOrDefault(key) ?? []).Distinct();
    }

    internal sealed class PendingRecordings(IEditablePlaylistProvider provider)
    {
        private readonly HashSet<Key> _keys = [];

        public bool TryAdd(ExternalMusicIdentity recording)
        {
            var keys = Keys(recording, provider).ToArray();
            if (keys.Any(_keys.Contains)) return false;
            _keys.UnionWith(keys);
            return true;
        }
    }

    internal static IEnumerable<ExternalMusicIdentity> Aliases(Track source)
    {
        yield return new ExternalMusicIdentity([new(source.Id.ProviderId, source.Id.RemoteId, "track-id")]);
        foreach (var group in source.ExternalIdentities)
            if (group.Namespace.Equals(source.Id.ProviderId, StringComparison.OrdinalIgnoreCase))
                yield return group;
    }

    private static IEnumerable<Key> Keys(Track track, IEditablePlaylistProvider? target)
    {
        foreach (var key in Keys(MusicCacheIdentity.FromTrackId(track.Id), target)) yield return key;
        foreach (var group in track.ExternalIdentities)
        foreach (var key in Keys(group, target))
            yield return key;
    }

    private static IEnumerable<Key> Keys(ExternalMusicIdentity group, IEditablePlaylistProvider? target)
    {
        foreach (var id in group.Ids)
        {
            // A shared audio hash does not identify a release when a song ID is known.
            if (string.Equals(id.Kind, "audio-hash", StringComparison.OrdinalIgnoreCase) &&
                group.GetValue("song-id") is not null) continue;
            foreach (var key in Keys(id, target)) yield return key;
        }
    }

    private static IEnumerable<Key> Keys(ExternalMusicId id, IEditablePlaylistProvider? target)
    {
        if (string.IsNullOrWhiteSpace(id.Value)) yield break;
        var ns = id.Namespace.ToLowerInvariant();
        var kind = id.Kind?.ToLowerInvariant() ?? "track-id";
        if (kind is not ("track-id" or "song-id" or "song-mid" or "audio-hash") &&
            target?.AcceptedPlaylistIdSchemes.Any(s => s.Accepts(id)) != true) yield break;
        yield return new(ns, kind == "audio-hash" ? id.Value.ToLowerInvariant() : id.Value, kind);

        if (target is null || !target.Id.Equals(ns, StringComparison.OrdinalIgnoreCase))
        {
            // Standalone local entries may only have their catalogue's native ID.
            if (kind is "song-id" or "song-mid") yield return new(ns, id.Value, "track-id");
            yield break;
        }
        if (kind == "track-id" && target.GetNativePlaylistId(id.Value) is { Kind: { } scheme } native)
        {
            var typed = scheme.ToLowerInvariant();
            yield return new(ns, typed == "audio-hash" ? native.Value.ToLowerInvariant() : native.Value, typed);
        }
    }
}
