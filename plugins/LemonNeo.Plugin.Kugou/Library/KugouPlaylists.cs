using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    private const int PlaylistPageSize = 30;
    private const int TrackPageSize = 300;
    private const string CloudRouter = "cloudlist.service.kugou.com";

    private sealed record PlaylistEntry(RemotePlaylistSummary Summary, string Collection, string? Version,
        string? Description, string? Sort = null, string? Tags = null);

    private sealed record PlaylistDirectory(List<PlaylistEntry> Entries, string? TotalVersion);

    private static string? Description(JsonElement value) => value.Text("intro", "description", "desc");

    private static bool IsPublicId(string value) => value.StartsWith("collection_", StringComparison.Ordinal) &&
        value.Length is > 11 and <= 128 && value.AsSpan(11).IndexOfAnyExcept("0123456789_") < 0;

    private static RemotePlaylistSummary? PublicSummary(JsonElement value)
    {
        var id = value.Text("global_collection_id", "gid", "list_create_gid");
        if (id is null || !IsPublicId(id) || value.Text("name", "specialname") is not { } name) return null;
        return new RemotePlaylistSummary($"public:{id}", name, value.Number("song_count", "count", "songcount"))
        {
            ArtworkUri = KugouTrackMapper.Artwork(value.Text("flexible_cover", "imgurl", "pic", "img", "cover"))
        };
    }

    public async IAsyncEnumerable<RemotePlaylistCollection> GetUserPlaylistCollectionsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var lists = await WithSessionAsync(async (session, ct) =>
        {
            var entries = await ReadPlaylistsAsync(session, ct);
            try
            {
                entries.AddRange(await ReadPurchasesAsync(session, ct));
            }
            catch (Exception error) when (error is ProviderException or KugouSessionExpiredException)
            {
                // An outage of the purchase history must not hide the user's cloud lists.
                _logger?.LogWarning("Could not load purchased Kugou albums.");
            }
            return entries;
        }, cancellationToken);
        foreach (var (id, name) in new[] { ("liked", "我喜欢"), ("created", "我创建的歌单"),
                     ("followed", "我收藏的歌单"), ("followed-albums", "我收藏的专辑"), ("purchased-albums", "我购买的专辑") })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = lists.Where(list => list.Collection == id).Select(list => list.Summary).ToArray();
            if (items.Length > 0) yield return new RemotePlaylistCollection(id, name, items);
        }
    }

    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var collection in GetUserPlaylistCollectionsAsync(cancellationToken))
        foreach (var playlist in collection.Playlists)
            yield return playlist;
    }

    private async Task<(JsonElement Items, string? TotalVersion)> GetPlaylistPageAsync(KugouSessionState session, int page,
        CancellationToken token)
    {
        var root = await Api.RequestAsync("v7/get_all_list", token, CloudRouter, new() { ["plat"] = "1" },
            new
            {
                userid = long.Parse(session.UserId, CultureInfo.InvariantCulture), token = session.Token,
                total_ver = 979, type = 2, page, pagesize = PlaylistPageSize
            }, session);
        var items = root.Field("data").Field("info");
        if (items.ValueKind == JsonValueKind.Undefined) items = root.Field("info");
        if (items.ValueKind != JsonValueKind.Array) throw new ProviderException("Invalid Kugou playlist response.");
        return (items, root.Text("total_ver") ?? root.Field("data").Text("total_ver"));
    }

    private async Task<List<PlaylistEntry>> ReadPlaylistsAsync(KugouSessionState session, CancellationToken token)
        => (await ReadPlaylistDirectoryAsync(session, token)).Entries;

    private async Task<PlaylistDirectory> ReadPlaylistDirectoryAsync(KugouSessionState session, CancellationToken token)
    {
        var lists = new List<PlaylistEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        JsonElement previous = default;
        string? totalVersion = null;
        for (var page = 1; ; page++)
        {
            var (entries, pageVersion) = await GetPlaylistPageAsync(session, page, token);
            totalVersion ??= pageVersion;
            if (page > 1 && JsonElement.DeepEquals(previous, entries))
                throw new ProviderException("Kugou returned a repeated playlist page.");
            previous = entries;
            foreach (var entry in entries.Items())
            {
                if (entry.Number("source") == 2)
                {
                    // listid is the user's subscription, not the catalogue album.
                    if (AlbumEntry(entry, false) is { } album && ids.Add(album.Summary.Id)) lists.Add(album);
                    continue;
                }
                var owned = entry.Text("list_create_userid") == session.UserId;
                var nativeId = owned ? entry.Text("listid") : entry.Text("list_create_gid", "global_collection_id", "gid");
                if (nativeId is null || nativeId == "0" || entry.Text("name", "specialname") is not { } name) continue;
                var id = owned ? $"cloud:{nativeId}" : $"public:{nativeId}";
                if (!ids.Add(id)) continue;
                var liked = entry.Number("is_def", "is_default") is 1 or 2 || name is "我喜欢" or "我喜欢的音乐";
                var favorite = owned && (nativeId == "2" && liked || entry.Number("is_def", "is_default") is 1 or 2 &&
                    name is "我喜欢" or "我喜欢的音乐");
                var summary = new RemotePlaylistSummary(id, name, entry.Number("song_count", "songcount", "count"))
                {
                    ArtworkUri = KugouTrackMapper.Artwork(entry.Text("pic", "imgurl", "cover", "img")),
                    IsEditable = owned && !liked,
                    IsFavorites = favorite
                };
                lists.Add(new PlaylistEntry(summary, !owned ? "followed" : liked ? "liked" : "created",
                    entry.Text("list_ver"), Description(entry), entry.Text("sort"),
                    entry.Text("tags", "tag")));
            }
            if (entries.GetArrayLength() < PlaylistPageSize) return new PlaylistDirectory(lists, totalVersion);
        }
    }

    private static PlaylistEntry? AlbumEntry(JsonElement entry, bool purchased)
    {
        var id = entry.Text("album_id", "albumid");
        if (!purchased && !KugouTrackMapper.ValidId(id))
            id = entry.Text("list_create_listid");
        if (!purchased && !KugouTrackMapper.ValidId(id))
            id = entry.Text("musiclib_id");
        if (!KugouTrackMapper.ValidId(id) || entry.Text("album_name", "name", "albumname") is not { } name)
            return null;
        var category = purchased ? "purchased-albums" : "followed-albums";
        var summary = new RemotePlaylistSummary($"{category}:{id}", name, entry.Number("song_count", "songcount"))
        {
            ArtworkUri = KugouTrackMapper.Artwork(entry.Text("cover", "pic", "imgurl", "img"))
        };
        return new PlaylistEntry(summary, category, null, Description(entry));
    }

    private async Task<List<PlaylistEntry>> ReadPurchasesAsync(KugouSessionState session, CancellationToken token)
    {
        var result = new List<PlaylistEntry>();
        var seen = new HashSet<string>();
        var offset = 0;
        for (var page = 1; ; page++)
        {
            var root = await Api.RequestAsync("openapi/v1/copyright/get_album_goods", token, body: new
            {
                appid = KugouRequestSigner.AppId, userid = long.Parse(session.UserId, CultureInfo.InvariantCulture),
                token = session.Token, page, pagesize = PlaylistPageSize, deleted = 0,
                clientver = KugouRequestSigner.ClientVersion.ToString(CultureInfo.InvariantCulture)
            }, session: session);
            var data = root.Field("data").ValueKind == JsonValueKind.Object ? root.Field("data") : root;
            var goods = data.Field("goods");
            if (goods.ValueKind != JsonValueKind.Array) throw new ProviderException("Missing purchased Kugou albums.");
            var before = seen.Count;
            foreach (var row in goods.Items())
                if (AlbumEntry(row, true) is { } album && seen.Add(album.Summary.Id)) result.Add(album);
            offset += goods.GetArrayLength();
            var total = data.Number("total");
            if (offset >= total || total is null && goods.GetArrayLength() < PlaylistPageSize) return result;
            if (seen.Count == before) throw new ProviderException("Kugou purchase pagination made no progress.");
        }
    }

    public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (IsPublicId(playlistId)) playlistId = $"public:{playlistId}";
        if (playlistId.StartsWith("public:", StringComparison.Ordinal) && IsPublicId(playlistId["public:".Length..]))
            return ReadTracksAsync(playlistId, null, null, cancellationToken);
        return WithSessionAsync((session, ct) => ReadPlaylistAsync(playlistId, session, ct), cancellationToken);
    }

    private async Task<RemotePlaylist?> ReadPlaylistAsync(string id, KugouSessionState session, CancellationToken token)
    {
        var lists = id.StartsWith("purchased-albums:", StringComparison.Ordinal)
            ? await ReadPurchasesAsync(session, token) : await ReadPlaylistsAsync(session, token);
        var entry = lists.FirstOrDefault(list => list.Summary.Id == id);
        if (entry is null) return null;
        if (entry.Collection is "followed-albums" or "purchased-albums")
        {
            var album = await GetAlbumAsync(id[(id.IndexOf(':') + 1)..], token);
            if (album is null) return null;
            return new RemotePlaylist
            {
                Id = id, ProviderId = ProviderId, Name = album.Album.Title, Tracks = album.Tracks,
                Description = album.Description ?? entry.Description, ArtworkUri = album.Album.ArtworkUri ?? entry.Summary.ArtworkUri,
                IsComplete = album.Tracks.Count > 0 && album.Tracks.All(HasRecordingDetails)
            };
        }
        return await ReadTracksAsync(id, entry, session, token);
    }

    private static bool HasRecordingIdentity(Track track) =>
        track.ExternalIdentities.Any(group => group.Namespace == ProviderId &&
            KugouTrackMapper.ValidId(group.GetValue("song-id")) && KugouTrackMapper.ValidHash(group.GetValue("audio-hash")));

    private static bool HasRecordingDetails(Track track) =>
        track.Artists.Count > 0 && track.Duration is not null && HasRecordingIdentity(track);

    private async Task<RemotePlaylist?> ReadTracksAsync(string id, PlaylistEntry? entry, KugouSessionState? session,
        CancellationToken token)
    {
        var list = entry?.Summary;
        var description = entry?.Description;
        var owned = entry is { Collection: "liked" or "created" };
        var nativeId = id[(id.IndexOf(':') + 1)..];
        var rows = new List<JsonElement>();
        var fileIds = new HashSet<string>();
        var expected = owned ? list!.TrackCount : null;
        var version = owned ? entry!.Version : null;
        var complete = true;
        JsonElement previous = default;
        for (var page = 1; ; page++)
        {
            var root = owned ? await ReadCloudPageAsync(session!, nativeId, page, token)
                : await ReadPublicPageAsync(nativeId, rows.Count, TrackPageSize, token);
            var data = root.Field("data");
            var info = data.Field("list_info");
            if (page == 1)
            {
                description = Description(info) ?? description ?? Description(data);
                if (!owned && PublicSummary(info) is { } summary)
                {
                    if (summary.Id != id) return null;
                    list = summary;
                }
            }
            var items = data.ValueKind == JsonValueKind.Array ? data :
                data.Field("info", "list", "songs", "lists", "songlist", "items");
            if (items.ValueKind == JsonValueKind.Undefined) items = root.Field("info");
            if (items.ValueKind != JsonValueKind.Array) throw new ProviderException("Missing Kugou playlist tracks.");
            var total = data.Number("total", "total_count", "song_count") ?? root.Number("total", "total_count")
                        ?? (owned ? null : data.Number("count") ?? info.Number("count", "song_count"));
            var currentVersion = data.Text("list_ver") ?? root.Text("list_ver") ?? info.Text("list_ver");
            var returnedId = data.Text("listid") ?? info.Text("listid");
            if (owned && returnedId is not null && returnedId != nativeId ||
                total is not null && expected is not null && total != expected ||
                currentVersion is not null && version is not null && version != currentVersion)
                complete = false;
            expected ??= total;
            version ??= currentVersion;
            var count = items.GetArrayLength();
            if (count == 0)
            {
                // An empty response needs confirmation from the track endpoint itself.
                if (rows.Count == 0 && total != 0) complete = false;
                break;
            }
            if (page > 1 && JsonElement.DeepEquals(previous, items))
            {
                complete = false;
                break;
            }
            previous = items;
            foreach (var row in items.Items())
            {
                // A file id denotes a list entry. Multiple entries may share the same recording.
                if (owned && row.Text("fileid", "file_id") is { } fileId && fileId != "0" && !fileIds.Add(fileId))
                    complete = false;
                rows.Add(row);
            }
            if (!complete || rows.Count >= expected || expected is null && count < TrackPageSize) break;
        }

        if (list is null)
        {
            if (_session is null) return null;
            var followed = await WithSessionAsync(ReadPlaylistsAsync, token);
            var match = followed.FirstOrDefault(item => item.Summary.Id == id);
            if (match is null) return null;
            list = match.Summary;
            description ??= match.Description;
        }
        var tracks = await MapTracksAsync(rows, token, cloudPlaylist: owned);
        if (owned && rows.Count > TrackPageSize && entry!.Version is not null)
        {
            var current = (await ReadPlaylistsAsync(session!, token)).FirstOrDefault(item => item.Summary.Id == id);
            complete &= current?.Version == version;
        }
        return new RemotePlaylist
        {
            Id = id, ProviderId = ProviderId, Name = list.Name, ArtworkUri = list.ArtworkUri, Tracks = tracks,
            EntryKeys = owned && fileIds.Count == rows.Count && tracks.Count == rows.Count
                ? rows.Select(row => row.Text("fileid", "file_id")!).ToArray() : null,
            OrderRevision = owned && fileIds.Count == rows.Count ? version : null,
            Description = description,
            // Cloud membership can be complete even when the catalogue has no duration or artist for a recording.
            IsComplete = complete && expected == rows.Count && tracks.Count == rows.Count &&
                         tracks.All(owned ? HasRecordingIdentity : HasRecordingDetails),
            IsEditable = entry is { Collection: "created" },
            IsFavorites = entry?.Summary.IsFavorites == true
        };
    }

    private Task<JsonElement> ReadCloudPageAsync(KugouSessionState session, string id, int page, CancellationToken token) =>
        Api.RequestAsync("v4/get_list_all_file_v3", token, CloudRouter, body: new
        {
            listid = id, userid = session.UserId, type = 0, page, pagesize = TrackPageSize, area_code = 1,
            allplatform = 1, show_cover = 1, token = session.Token
        }, session: session);

    private Task<JsonElement> ReadPublicPageAsync(string id, int offset, int size, CancellationToken token) =>
        Api.RequestAsync("pubsongs/v2/get_other_list_file_nofilt", token, query: new()
        {
            ["global_collection_id"] = id, ["plat"] = "1", ["type"] = "1", ["mode"] = "1",
            ["personal_switch"] = "1", ["area_code"] = "1", ["extend_fields"] = "abtags,hot_cmt,popularization",
            ["begin_idx"] = offset.ToString(CultureInfo.InvariantCulture),
            ["pagesize"] = size.ToString(CultureInfo.InvariantCulture)
        });

    private async Task<IReadOnlyList<Track>> MapTracksAsync(IReadOnlyList<JsonElement> rows, CancellationToken token,
        bool enrichArtwork = false, bool cloudPlaylist = false)
    {
        var tracks = rows.Select(KugouTrackMapper.Track).ToArray();
        var missing = new Dictionary<int, string>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (tracks[i] is { } track && HasRecordingDetails(track) && (!enrichArtwork || track.ArtworkUri is not null))
                continue;
            if ((KugouTrackMapper.SongId(rows[i]) ?? KugouTrackMapper.Hash(rows[i])) is { } key)
                missing[i] = key;
        }
        if (missing.Count > 0)
        {
            Dictionary<string, Track> details;
            try
            {
                details = await GetDetailsAsync(missing.Values, token);
            }
            catch (ProviderException) when (enrichArtwork || cloudPlaylist &&
                tracks.All(track => track is not null && HasRecordingIdentity(track)))
            {
                // Optional catalogue details must not block an otherwise verified cloud playlist.
                return tracks.OfType<Track>().ToArray();
            }
            foreach (var (index, key) in missing)
            {
                if (!details.TryGetValue(key, out var detail)) continue;
                var original = tracks[index];
                if (original is not null && original.ExternalIds.Any(existing =>
                    detail.ExternalIds.Any(other => other.Kind == existing.Kind && other.Value != existing.Value)))
                    continue;
                tracks[index] = original is null ? detail : original with
                {
                    Artists = original.Artists.Count > 0 ? original.Artists : detail.Artists,
                    Album = original.Album ?? detail.Album,
                    Duration = original.Duration ?? detail.Duration,
                    ArtworkUri = original.ArtworkUri ?? detail.ArtworkUri,
                    ExternalIds = original.ExternalIds.Concat(detail.ExternalIds).DistinctBy(id => id.Kind).ToArray()
                };
            }
        }
        return tracks.OfType<Track>().ToArray();
    }
}
