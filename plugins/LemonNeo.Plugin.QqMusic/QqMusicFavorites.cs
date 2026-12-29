using System.Globalization;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.QqMusic;

internal sealed partial class QqMusicApiClient
{
    // Directory 201 is the signed-in user's favorites. The regular playlist RPC can
    // reject this directory with 80105 even when GetPlaylistByUin succeeded.
    private async Task ChangeFavoritesAsync(QqMusicCredentials session, QqOwnedPlaylist owned,
        IReadOnlyList<Track> tracks, bool add, CancellationToken ct)
    {
        if (!long.TryParse(owned.Summary.Id["playlist:".Length..], NumberStyles.None, CultureInfo.InvariantCulture,
                out var tid) || tid <= 0)
            throw new ProviderException("QQ Music returned an invalid favorites playlist ID.");
        var songs = new HashSet<(long Id, int Type)>();
        string? singleMid = null;
        foreach (var track in tracks)
        {
            var identity = NativeIdentity(track);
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
            if (tracks.Count == 1) singleMid = actualMid;
        }
        if (songs.Count == 0) return;

        var method = add ? "AddSonglist" : "DelSonglist";
        var root = await SendAssetRpcAsync(session, "music.musicasset.PlaylistDetailWrite", method, new
        {
            bFmtUtf8 = true, dirId = 201, dirName = owned.Summary.Name, tid,
            v_songInfo = songs.Select(song => new { songId = song.Id, songType = song.Type }).ToArray()
        }, ct);
        // Never retry a rejected write. A stale local list may be missing an existing favorite.
        if (add && singleMid is not null && IsFavoriteRejected(root))
        {
            var saved = await ReadFavoriteStateAsync(session, singleMid, ct);
            if (saved == true) return; // Normal playlist sync still has to confirm the entry.
            throw new ProviderException(saved == false
                ? "QQ 音乐拒绝了添加请求（80105），已确认歌曲未在「我喜欢」中。请在 LemonNeo 中重新登录 QQ 音乐后再试。"
                : "QQ 音乐拒绝了添加请求（80105），未能核实收藏状态。请在 QQ 音乐中确认后同步歌单。");
        }
        try
        {
            EnsureFavoriteWrite(root, method);
        }
        catch (QqSessionExpiredException)
        {
            // WithSessionAsync retries expired reads. Never replay a write after it has been sent.
            throw new ProviderException("QQ 音乐登录已过期，请重新登录后同步歌单。");
        }
    }

    private static void EnsureFavoriteWrite(JsonElement root, string method)
    {
        var result = ReadMobileResult(root, method);
        var acknowledged = result.TryGetProperty("retCode", out _);
        if (result.TryGetProperty("data", out var dataNode))
        {
            EnsureMobileStatus(dataNode, method, required: false);
            acknowledged |= dataNode.TryGetProperty("retCode", out _);
        }
        if (!acknowledged) throw new ProviderException("QQ Music did not confirm the favorites change.");
        // The host now refreshes the linked playlist and checks membership before showing success.
    }

    private static bool IsFavoriteRejected(JsonElement root)
    {
        static bool Rejected(JsonElement node) =>
            ReadInt32(node, "code") == 80105 || ReadInt32(node, "retCode") == 80105 || ReadInt32(node, "subcode") == 80105;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (Rejected(root)) return true;
        if (ReadInt32(root, "code") != 0 || !TryGetObject(root, out var result, "req_0")) return false;
        return Rejected(result) || ReadInt32(result, "code") == 0 &&
            TryGetObject(result, out var data, "data") && Rejected(data);
    }

    private async Task<bool?> ReadFavoriteStateAsync(QqMusicCredentials session, string mid, CancellationToken ct)
    {
        try
        {
            const string method = "IsSongFanByMid";
            var root = await SendAssetRpcAsync(session, "music.musicasset.SongFavRead", method,
                new { v_songMid = new[] { mid } }, ct);
            var data = ReadMobileData(root, method);
            if (TryGetObject(data, out var states, "m_fan") && states.TryGetProperty(mid, out var state) &&
                state.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return state.GetBoolean();
        }
        catch (Exception e) when (e is ProviderException or QqSessionExpiredException or HttpRequestException or IOException ||
                                  e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Keep the original rejection. Letting an expired status read escape would replay the write.
        }
        return null;
    }
}
