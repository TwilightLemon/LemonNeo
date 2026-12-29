using System.Globalization;
using System.Text;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.QqMusic;

internal sealed partial class QqMusicApiClient
{
    // Directory 201 is the signed-in user's favorites. The regular playlist RPC can
    // reject this directory with 80105 even when GetPlaylistByUin succeeded.
    private async Task ChangeFavoritesAsync(QqMusicCredentials session, IReadOnlyList<Track> tracks,
        bool add, CancellationToken ct)
    {
        var (key, _) = QqMusicUserPlugin.FeedbackLogin(session);
        // Saved Gtk values may predate a ticket rotation. Bind both fields to this request's login.
        var gtk = QqMusicUserPlugin.CalculateGtk(key);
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
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            comm = new
            {
                uin = session.UserId, authst = key, format = "json", ct = 24, cv = 4747474,
                platform = "yqq.json", g_tk = gtk, g_tk_new_20200303 = gtk,
                inCharset = "utf-8", outCharset = "utf-8", notice = 0, needNewCode = 1
            },
            playlist = new
            {
                module = "music.musicasset.PlaylistDetailWrite", method,
                param = new
                {
                    dirId = 201,
                    v_songInfo = songs.Select(song => new { songId = song.Id, songType = song.Type }).ToArray()
                }
            }
        }, RpcJson);
        using var response = await SendWebRequestAsync(json, session.Cookie, ct);
        var root = response.RootElement;
        // Never retry a rejected write. A stale local list may be missing an existing favorite.
        if (add && singleMid is not null && IsFavoriteRejected(root))
        {
            var saved = await ReadFavoriteStateAsync(session, singleMid, ct);
            if (saved == true) return; // Normal playlist sync still has to confirm the entry.
            throw new ProviderException(saved == false
                ? "QQ 音乐拒绝了添加请求（80105），已确认歌曲未在「我喜欢」中。"
                : "QQ 音乐拒绝了添加请求（80105），未能核实收藏状态。请在 QQ 音乐中确认后同步歌单。");
        }
        EnsureFavoriteStatus(root, method, required: true);
        if (!TryGetObject(root, out var result, "playlist")) throw new ProviderException(PlaylistEditFailed);
        EnsureFavoriteStatus(result, method, required: true);
        var acknowledged = result.TryGetProperty("retCode", out _);
        if (result.TryGetProperty("data", out var dataNode))
        {
            EnsureFavoriteStatus(dataNode, method, required: false);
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
        if (ReadInt32(root, "code") != 0 || !TryGetObject(root, out var result, "playlist")) return false;
        return Rejected(result) || ReadInt32(result, "code") == 0 &&
            TryGetObject(result, out var data, "data") && Rejected(data);
    }

    private async Task<bool?> ReadFavoriteStateAsync(QqMusicCredentials session, string mid, CancellationToken ct)
    {
        try
        {
            var data = await CallAsync("music.musicasset.SongFavRead", "IsSongFanByMid",
                new { v_songMid = new[] { mid } }, ct, session.Cookie, session.UserId);
            EnsureFavoriteStatus(data, "IsSongFanByMid", required: false);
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

    private static void EnsureFavoriteStatus(JsonElement node, string method, bool required)
    {
        if (node.ValueKind != JsonValueKind.Object) throw new ProviderException(PlaylistEditFailed);
        EnsureApiSuccess(node, method);
        if ((required || node.TryGetProperty("code", out _)) && ReadInt32(node, "code") != 0)
            throw new ProviderException(PlaylistEditFailed);
        foreach (var field in new[] { "subcode", "retCode" })
        {
            if (!node.TryGetProperty(field, out _)) continue;
            var status = ReadInt32(node, field) ?? throw new ProviderException(PlaylistEditFailed);
            if (status != 0) throw new ProviderException($"QQ Music {method} returned {field} {status}.");
        }
    }

    private async Task<JsonDocument> SendWebRequestAsync(byte[] json, string cookie, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var uri = $"https://u6.y.qq.com/cgi-bin/musics.fcg?_={now}&encoding=ag-1&sign={QqMusicWebProtocol.Sign(json)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(QqMusicWebProtocol.EncodeRequest(json), Encoding.ASCII, "text/plain")
        };
        request.Headers.Referrer = new Uri("https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        request.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"QQ Music returned HTTP {(int)response.StatusCode}.");
        await response.Content.LoadIntoBufferAsync(1024 * 1024, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        // The gateway can return a plain JSON error before dispatching the request.
        if (!bytes.AsSpan().TrimStart(" \t\r\n"u8).StartsWith("{"u8))
            QqMusicWebProtocol.DecodeResponse(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        return await ReadRpcJsonAsync(stream, ct);
    }
}
