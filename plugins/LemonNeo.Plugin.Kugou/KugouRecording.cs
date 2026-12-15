using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

internal sealed record KugouRecording(string Hash, string SongId = "0", string AlbumId = "0")
{
    private const string Provider = MusicIdNamespaces.KugouMusic;
    internal static readonly MusicIdScheme AudioHash = new(Provider, "audio-hash");
    private static readonly MusicIdScheme Song = new(Provider, "song-id");

    public static KugouRecording FromTrack(string hash, Track? track)
    {
        // A matched library track may have an album or native ID from a different catalogue.
        if (track is null || track.ExternalIds.Any(id => AudioHash.Accepts(id) &&
                !hash.Equals(id.Value, StringComparison.OrdinalIgnoreCase))) return new(hash);

        var songId = NativeId(track.Id);
        foreach (var id in track.ExternalIds.Where(Song.Accepts))
        {
            if (!KugouTrackMapper.ValidId(id.Value)) continue;
            if (songId is not null && songId != id.Value) return new(hash);
            songId = id.Value;
        }

        var albumId = NativeId(track.Album?.Id);
        return new(hash, songId ?? "0", albumId ?? "0");
    }

    private static string? NativeId(MusicItemId? id) =>
        id is { } value && Provider.Equals(value.ProviderId, StringComparison.OrdinalIgnoreCase) &&
        KugouTrackMapper.ValidId(value.RemoteId) ? value.RemoteId : null;

    // Hash-only imports lack the recording ID that Kugou needs to authorize higher qualities.
    public async Task<KugouRecording> ResolveSongIdAsync(KugouApiClient api, KugouSession session, string quality,
        CancellationToken token)
    {
        if (SongId != "0" || quality == "128") return this;

        try
        {
            var root = await api.RequestAsync("v2/get_res_privilege/lite", token, "media.store.kugou.com", body: new
            {
                appid = KugouRequestSigner.AppId, clientver = KugouRequestSigner.ClientVersion,
                area_code = 1, behavior = "play", need_hash_offset = 1, relate = 1, support_verify = 1,
                resource = new[] { new { type = "audio", page_id = 0, hash = Hash, album_id = AlbumId } },
                qualities = new[] { quality }
            }, session: session);
            foreach (var item in root.Field("data").Items())
            {
                if (KugouTrackMapper.Hash(item) != Hash || KugouTrackMapper.SongId(item) is not { } songId) continue;
                var albumId = item.Text("album_id");
                if (AlbumId != "0" && albumId != AlbumId) continue;
                return new(Hash, songId, albumId is not null && KugouTrackMapper.ValidId(albumId) ? albumId : AlbumId);
            }
        }
        catch (ProviderException)
        {
            // This lookup is optional. The authorization endpoint still decides playback access.
        }
        return this;
    }
}
