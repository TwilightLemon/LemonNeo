using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

/// <summary>Recognises the same recording across provider namespaces without comparing titles.</summary>
public static class TrackIdentity
{
    public static bool Matches(Track first, Track second) =>
        first.Id == second.Id || Keys(first).Any(key => Keys(second).Contains(key));

    public static bool Contains(Playlist playlist, Track track)
    {
        var index = new Index([track]);
        return playlist.Items.Any(item => index.Contains(item.Track));
    }

    private readonly record struct Key(string Provider, string Value, string Kind);

    /// <summary>Index the smaller batch once when comparing many tracks to many playlist entries.</summary>
    public sealed class Index
    {
        private readonly HashSet<Key> _keys = [];

        public Index(IEnumerable<Track> tracks)
        {
            foreach (var track in tracks) Add(track);
        }

        public bool Contains(Track track) => Keys(track).Any(_keys.Contains);
        public void Add(Track track) => _keys.UnionWith(Keys(track));
    }

    internal static IEnumerable<ExternalMusicIdentity> Aliases(Track source)
    {
        yield return new ExternalMusicIdentity([new(source.Id.ProviderId, source.Id.RemoteId, "track-id")]);
        foreach (var group in source.ExternalIdentities)
            if (group.Namespace.Equals(source.Id.ProviderId, StringComparison.OrdinalIgnoreCase))
                yield return group;
    }

    /// <summary>Builds a provider-native view of a track from one already matched identity group.</summary>
    internal static Track? NativeCandidate(string providerId, Track track)
    {
        var group = track.ExternalIdentities.FirstOrDefault(identity =>
            identity.Namespace.Equals(providerId, StringComparison.OrdinalIgnoreCase) &&
            identity.Ids.Any(id => id.Kind is "song-id" or "song-mid" or "audio-hash" or null));
        if (group is null) return null;
        var remoteId = providerId.ToLowerInvariant() switch
        {
            "qqmusic" => group.GetValue("song-mid") ?? group.GetValue("song-id"),
            "kugou" => group.GetValue("song-id") ?? group.GetValue("audio-hash"),
            _ => group.GetValue("song-id") ?? group.Ids.FirstOrDefault(id => id.Kind is null or "song-id")?.Value
        };
        if (string.IsNullOrWhiteSpace(remoteId)) return null;
        return track with { Id = new MusicItemId(providerId, remoteId), ExternalIdentities = [group] };
    }

    private static IEnumerable<Key> Keys(Track track)
    {
        var provider = track.Id.ProviderId.ToLowerInvariant();
        var id = track.Id.RemoteId;
        yield return new(provider, id, "track-id");
        if (provider == "netease" || provider == "kugou" && id.All(char.IsAsciiDigit))
            yield return new(provider, id, "song-id");
        else if (provider == "qqmusic")
            yield return new(provider, id, id.All(char.IsAsciiDigit) ? "song-id" : "song-mid");

        foreach (var group in track.ExternalIdentities)
        {
            var ns = group.Namespace.ToLowerInvariant();
            foreach (var external in group.Ids)
            {
                var kind = external.Kind?.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(external.Value) ||
                    kind is not ("track-id" or "song-id" or "song-mid" or "audio-hash" or null)) continue;
                // A shared hash is not sufficient to merge distinct Kugou releases with different MixSongIDs.
                if (kind == "audio-hash" && ns == "kugou" && group.GetValue("song-id") is not null) continue;
                var value = kind == "audio-hash" ? external.Value.ToLowerInvariant() : external.Value;
                yield return new(ns, value, kind ?? "track-id");
            }
        }
    }
}
