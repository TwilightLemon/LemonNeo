using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;
using static LemonNeo.Plugin.QqMusic.QqMusicTrackMapper;

namespace LemonNeo.Plugin.QqMusic;

internal sealed class QqSessionExpiredException(string operation, long code)
    : LemonNeoException($"QQ Music {operation} API returned code {code}.");

internal sealed partial class QqMusicApiClient(HttpClient httpClient)
{
    private const string ProviderId = MusicIdNamespaces.QQMusic;

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
        "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/119.0.0.0 Safari/537.36";

    internal static readonly Uri RpcUri = new("https://u.y.qq.com/cgi-bin/musicu.fcg");
    private static readonly JsonSerializerOptions RpcJson = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public async Task<JsonElement> CallAsync(string module, string method, object parameters, CancellationToken ct,
        string? cookie = null, string userId = "0", int? loginType = null,
        string responseKey = "req", string? musicKey = null)
    {
        var comm = new Dictionary<string, object>
        {
            ["ct"] = 24,
            ["cv"] = 0,
            ["platform"] = "yqq",
            ["uin"] = userId,
            ["format"] = "json"
        };
        if (cookie is not null)
        {
            var gtk = musicKey is null ? QqMusicUserPlugin.RpcGtk(cookie) : QqMusicUserPlugin.CalculateGtk(musicKey);
            comm["g_tk"] = gtk;
            if (musicKey is not null) comm["g_tk_new_20200303"] = gtk;
        }
        if (loginType.HasValue)
        {
            comm["tmeAppID"] = "qqmusic";
            comm["tmeLoginType"] = loginType.Value;
        }
        if (musicKey is not null)
        {
            comm["ct"] = 11;
            comm["cv"] = comm["v"] = 14090008;
            comm["chid"] = "10003505";
            comm["authst"] = musicKey;
            comm["qq"] = userId;
            comm.Remove("platform");
        }
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["comm"] = comm,
            [responseKey] = new { module, method, param = parameters }
        }, RpcJson);
        using var request = cookie is null
            ? new HttpRequestMessage(HttpMethod.Get, RpcUri + "?format=json&data=" + Uri.EscapeDataString(payload))
            : new HttpRequestMessage(HttpMethod.Post, RpcUri)
            {
                Content = new StringContent(payload, Encoding.UTF8,
                    musicKey is null ? "application/x-www-form-urlencoded" : "application/json")
            };
        request.Headers.Referrer = new Uri("https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"QQ Music returned HTTP {(int)response.StatusCode}.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await ReadRpcJsonAsync(stream, ct);
        EnsureRpcStatus(document.RootElement, method, required: musicKey is not null);
        if (!TryGetObject(document.RootElement, out var result, responseKey))
            throw new ProviderException($"QQ Music returned no response for {method}.");
        EnsureRpcStatus(result, method, required: musicKey is not null);
        var hasData = TryGetObject(result, out var data, "data");
        if (hasData && musicKey is not null)
            EnsureRpcStatus(data, method, required: false);
        // Playlist writes can acknowledge the operation on either the request node or its data.
        if (musicKey is not null) return result.Clone();
        return hasData ? data.Clone() : default;
    }

    private static async Task<JsonDocument> ReadRpcJsonAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new ProviderException("QQ Music returned an invalid JSON response.", exception);
        }
    }

    public async Task<QqMusicProfile> GetProfileAsync(
        QqMusicCredentials authentication,
        CancellationToken cancellationToken)
    {
        var userId = Uri.EscapeDataString(authentication.UserId);
        using var document = await GetJsonAsync(
            $"https://c.y.qq.com/rsc/fcgi-bin/fcg_get_profile_homepage.fcg?" +
            $"loginUin={userId}&hostUin=0&format=json&inCharset=utf8&outCharset=utf-8&" +
            $"notice=0&platform=yqq&needNewCode=0&cid=205360838&ct=20&userid={userId}&g_tk={authentication.Gtk}&" +
            "reqfrom=1&reqtype=0",
            authentication.Cookie,
            cancellationToken);
        EnsureApiSuccess(document.RootElement, "profile");
        if (!TryGetObject(document.RootElement, out var data, "data") ||
            !TryGetObject(data, out var creator, "creator") ||
            string.IsNullOrWhiteSpace(ReadString(creator, "nick")))
            throw new ProviderException(
                "QQ Music returned an invalid user profile.");

        return new QqMusicProfile(authentication.UserId, ReadString(creator, "nick")!,
            ParseHttpsUri(ReadString(creator, "headpic")));
    }

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetFollowedPlaylistsAsync(
        QqMusicCredentials authentication,
        CancellationToken cancellationToken)
    {
        const int pageSize = 25;
        var result = new List<RemotePlaylistSummary>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var start = 0; start < 1000; start += pageSize)
        {
            var userId = Uri.EscapeDataString(authentication.UserId);
            using var document = await GetJsonAsync(
                $"https://c.y.qq.com/fav/fcgi-bin/fcg_get_profile_order_asset.fcg?" +
                $"g_tk={authentication.Gtk}&loginUin={userId}&hostUin=0&format=json&" +
                $"inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq&needNewCode=0&" +
                $"ct=20&cid=205360956&userid={userId}&reqtype=3&sin={start}&ein={start + pageSize - 1}",
                authentication.Cookie,
                cancellationToken);
            EnsureApiSuccess(document.RootElement, "followed playlists");
            if (!TryGetObject(document.RootElement, out var data, "data") ||
                !TryGetArray(data, out var playlists, "cdlist"))
                break;

            var pageCount = 0;
            var addedCount = 0;
            foreach (var item in playlists.EnumerateArray())
            {
                pageCount++;
                if (!TryReadIdentifier(item, out var id, "dissid") || !seen.Add(id)) continue;

                addedCount++;
                result.Add(new RemotePlaylistSummary(
                    $"playlist:{id}",
                    ReadString(item, "dissname") ?? id,
                    ReadTrackCount(item))
                {
                    ArtworkUri = ParseHttpsUri(ReadString(item, "logo"))
                });
            }

            if (pageCount < pageSize || addedCount == 0) break;
        }

        return result;
    }

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetFollowedAlbumsAsync(
        QqMusicCredentials authentication,
        CancellationToken cancellationToken)
    {
        const int pageSize = 90;
        var result = new List<RemotePlaylistSummary>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var start = 0; ; start += pageSize)
        {
            var userId = Uri.EscapeDataString(authentication.UserId);
            using var document = await GetJsonAsync(
                $"https://c.y.qq.com/fav/fcgi-bin/fcg_get_profile_order_asset.fcg?" +
                $"g_tk={authentication.Gtk}&loginUin={userId}&hostUin=0&format=json&" +
                $"inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq&needNewCode=0&" +
                $"ct=20&cid=205360956&userid={userId}&reqtype=2&sin={start}&ein={start + pageSize - 1}",
                authentication.Cookie,
                cancellationToken);
            EnsureApiSuccess(document.RootElement, "followed albums");
            if (!TryGetObject(document.RootElement, out var data, "data") ||
                !TryGetArray(data, out var albums, "albumlist"))
                break;

            var addedCount = 0;
            foreach (var item in albums.EnumerateArray())
            {
                if (!TryReadIdentifier(item, out var id, "albummid") || !seen.Add(id)) continue;

                addedCount++;
                result.Add(new RemotePlaylistSummary(
                    $"album:{id}",
                    ReadString(item, "albumname") ?? id,
                    ReadTrackCount(item))
                {
                    ArtworkUri = ParseHttpsUri(ReadString(item, "pic")) ?? GetAlbumArtworkUri(id)
                });
            }

            if (ReadInt32(data, "has_more") == 0 || albums.GetArrayLength() < pageSize || addedCount == 0) break;
        }

        return result;
    }

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetPurchasedAlbumsAsync(
        QqMusicCredentials authentication,
        CancellationToken cancellationToken)
    {
        const int pageSize = 50;
        var result = new List<RemotePlaylistSummary>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var start = 0; start < 1000; start += pageSize)
        {
            using var document = await GetJsonAsync(
                $"https://c.y.qq.com/shop/fcgi-bin/fcg_get_order?from=1&cmd=sales_album&" +
                $"type=1&format=json&inCharset=utf-8&outCharset=utf-8&notice=0&platform=yqq&" +
                $"needNewCode=1&uin={Uri.EscapeDataString(authentication.UserId)}&" +
                $"g_tk={authentication.Gtk}&start={start}&num={pageSize}",
                authentication.Cookie,
                cancellationToken);
            EnsureApiSuccess(document.RootElement, "purchased albums");
            if (!TryGetObject(document.RootElement, out var data, "data") ||
                !TryGetArray(data, out var albums, "albumlist"))
                break;

            var pageCount = 0;
            var addedCount = 0;
            foreach (var item in albums.EnumerateArray())
            {
                pageCount++;
                if (!TryReadIdentifier(item, out var id, "albummid") || !seen.Add(id)) continue;

                addedCount++;
                result.Add(new RemotePlaylistSummary(
                    $"album:{id}",
                    ReadString(item, "album_name") ?? id,
                    ReadTrackCount(item))
                {
                    ArtworkUri = GetAlbumArtworkUri(id)
                });
            }

            if (pageCount < pageSize || addedCount == 0) break;
        }

        return result;
    }

    public async Task<RemotePlaylist?> GetPlaylistAsync(
        QqMusicCredentials authentication,
        string playlistId,
        CancellationToken cancellationToken,
        Dictionary<string, (long Id, int Type)>? nativeEntries = null)
    {
        using var document = await GetJsonAsync(
            $"https://c.y.qq.com/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg?" +
            $"type=1&json=1&utf8=1&onlysong=0&disstid={playlistId}&format=json&" +
            $"g_tk={authentication.Gtk}&loginUin={Uri.EscapeDataString(authentication.UserId)}&" +
            "hostUin=0&inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq&needNewCode=0",
            authentication.Cookie,
            cancellationToken);
        EnsureApiSuccess(document.RootElement, "playlist");
        if (!TryGetArray(document.RootElement, out var playlists, "cdlist") ||
            playlists.GetArrayLength() == 0)
            return null;

        var playlist = playlists[0];
        // The detail endpoint's dissid is an internal directory identifier. The request uses disstid.
        if (ReadString(playlist, "disstid") is { Length: > 0 } returnedId && returnedId != playlistId)
            throw new ProviderException("QQ Music returned a different playlist.");
        if (ReadInt64(playlist, "code") is { } playlistCode && playlistCode != 0)
            throw new ProviderException($"QQ Music playlist API returned code {playlistCode}.");

        var tracks = MapTrackArray(playlist, "songlist");
        var complete = IsCompleteTrackArray(playlist, "songlist", tracks.Count);
        if (nativeEntries is not null && complete)
        {
            var index = 0;
            foreach (var row in playlist.GetProperty("songlist").EnumerateArray())
            {
                var id = ReadInt64(row, "songid") ?? ReadInt64(row, "id");
                var type = ReadInt32(row, "songtype") ?? ReadInt32(row, "type") ?? ReadInt32(row, "songType");
                if (id is not > 0 || type is not >= 0)
                    throw new ProviderException("QQ Music did not provide the song ID and type for every playlist entry.");
                nativeEntries.TryAdd(tracks[index++].Id.RemoteId, (id.Value, type.Value));
            }
        }
        return new RemotePlaylist
        {
            Id = $"playlist:{playlistId}",
            ProviderId = ProviderId,
            Name = ReadString(playlist, "dissname") ?? playlistId,
            Description = ReadString(playlist, "desc"),
            ArtworkUri = ParseHttpsUri(ReadString(playlist, "logo") ?? ReadString(playlist, "picurl")),
            IsComplete = complete,
            Tracks = tracks
        };
    }

    public async Task<RemotePlaylist?> GetAlbumAsync(
        QqMusicCredentials authentication,
        string albumMid,
        CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync(
            $"https://c.y.qq.com/v8/fcg-bin/fcg_v8_album_info_cp.fcg?ct=24&" +
            $"albummid={Uri.EscapeDataString(albumMid)}&g_tk={authentication.Gtk}&" +
            $"loginUin={Uri.EscapeDataString(authentication.UserId)}&hostUin=0&format=json&" +
            "inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq.json&needNewCode=0&" +
            "song_begin=0&song_num=999",
            authentication.Cookie,
            cancellationToken);
        EnsureApiSuccess(document.RootElement, "album");
        if (!TryGetObject(document.RootElement, out var album, "data")) return null;

        var tracks = MapTrackArray(album, "list");
        return new RemotePlaylist
        {
            Id = $"album:{albumMid}",
            ProviderId = ProviderId,
            Name = ReadString(album, "name") ?? albumMid,
            Description = ReadString(album, "desc"),
            ArtworkUri = ParseHttpsUri(ReadString(album, "pic")) ?? GetAlbumArtworkUri(albumMid),
            IsComplete = IsCompleteTrackArray(album, "list", tracks.Count),
            Tracks = tracks
        };
    }

    public async Task<Track?> GetTrackAsync(
        QqMusicCredentials? authentication,
        ExternalMusicId id,
        CancellationToken cancellationToken)
    {
        var trackId = id.Value;
        if (trackId is not { Length: > 0 and <= 128 } || !trackId.All(char.IsAsciiLetterOrDigit)) return null;
        // Only the native track key lacks the endpoint discriminator.
        var kind = id.Kind?.ToLowerInvariant();
        if (kind == "track-id") kind = trackId.All(char.IsAsciiDigit) ? "song-id" : "song-mid";
        if (kind == "song-id" && !trackId.All(char.IsAsciiDigit)) return null;
        var scheme = new MusicIdScheme(ProviderId, kind);

        var userId = authentication?.UserId ?? "0";
        var gtk = authentication?.Gtk ?? 5381;
        var idParameter = scheme.Kind == "song-id" ? "songid" : "songmid";
        using var document = await GetJsonAsync(
            $"https://c.y.qq.com/v8/fcg-bin/fcg_play_single_song.fcg?" +
            $"{idParameter}={Uri.EscapeDataString(trackId)}&tpl=yqq_song_detail&format=json&" +
            $"g_tk={gtk}&loginUin={Uri.EscapeDataString(userId)}&hostUin=0&" +
            "inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq&needNewCode=0",
            authentication?.Cookie ?? string.Empty,
            cancellationToken);
        EnsureApiSuccess(document.RootElement, "track detail");
        if (!TryGetArray(document.RootElement, out var tracks, "data") ||
            tracks.GetArrayLength() == 0)
            return null;

        return TryMapTrack(tracks[0]) is { } track &&
               track.ExternalIds.Any(id => scheme.Accepts(id) && id.Value == trackId)
            ? track
            : null;
    }

    private async Task<JsonDocument> GetJsonAsync(
        string uri,
        string cookie,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        request.Headers.Referrer = new Uri("https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException(
                $"QQ Music request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new ProviderException("QQ Music returned an invalid JSON response.", exception);
        }
    }

    internal static void EnsureApiSuccess(JsonElement root, string operation)
    {
        if (ReadInt64(root, "code") is not { } code || code == 0) return;
        if (code is 1000 or 104400 or 104401) throw new QqSessionExpiredException(operation, code);
        throw new ProviderException($"QQ Music {operation} API returned code {code}.");
    }
}
