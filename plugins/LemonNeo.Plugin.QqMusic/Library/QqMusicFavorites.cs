using System.Globalization;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;

namespace LemonNeo.Plugin.QqMusic;

internal sealed partial class QqMusicApiClient
{
    private async Task ChangeFavoritesAsync(QqMusicCredentials session, QqOwnedPlaylist owned,
        IReadOnlyList<ExternalMusicIdentity> recordings, bool add, CancellationToken ct)
    {
        if (!long.TryParse(owned.Summary.Id["playlist:".Length..], NumberStyles.None, CultureInfo.InvariantCulture,
                out var tid) || tid <= 0)
            throw new ProviderException("QQ Music returned an invalid favorites playlist ID.");
        var songs = new HashSet<(long Id, int Type)>();
        foreach (var identity in recordings)
        {
            if (!identity.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase))
                throw new ProviderException("Not a QQ Music recording.");
            var mid = identity.GetValue("song-mid");
            var id = identity.GetValue("song-id");
            object query = mid is not null ? new { song_mid = mid } :
                long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                    ? new { song_id = number } : throw new ProviderException("Missing QQ Music song ID.");
            var data = await CallAsync("music.pf_song_detail_svr", "get_song_detail_yqq", query, ct,
                session.Cookie, session.UserId);
            if (data.ValueKind != JsonValueKind.Object || !TryGetObject(data, out var song, "track_info") ||
                ReadString(song, "mid") is not { Length: > 0 } actualMid || mid is not null && actualMid != mid ||
                ReadInt64(song, "id") is not long actualId || actualId <= 0 ||
                id is not null && actualId.ToString(CultureInfo.InvariantCulture) != id ||
                ReadInt32(song, "type") is not int type || type < 0)
                throw new ProviderException("QQ Music could not verify the recording. Favorites were not changed.");
            songs.Add((actualId, type));
        }
        if (songs.Count == 0) return;

        var method = add ? "AddSonglist" : "DelSonglist";
        var root = await SendAssetRpcAsync(session, "music.musicasset.PlaylistDetailWrite", method, new
        {
            bFmtUtf8 = true, dirId = 201, dirName = owned.Summary.Name, tid,
            v_songInfo = songs.Select(song => new { songId = song.Id, songType = song.Type }).ToArray()
        }, ct);
        EnsureFavoriteWrite(root, method);
    }

    private static void EnsureFavoriteWrite(JsonElement root, string method)
    {
        var result = ReadMobileResult(root, method);
        var acknowledged = result.TryGetProperty("retCode", out _);
        if (result.TryGetProperty("data", out var dataNode))
        {
            EnsureRpcStatus(dataNode, method, required: false);
            acknowledged |= dataNode.TryGetProperty("retCode", out _);
        }
        if (!acknowledged) throw new ProviderException("QQ Music did not confirm the favorites change.");
        // The host now refreshes the linked playlist and checks membership before showing success.
    }
}
