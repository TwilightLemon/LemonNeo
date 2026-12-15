using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    private const int PlaylistPageSize = 30;
    private const int TrackPageSize = 300;
    private const string CloudRouter = "cloudlist.service.kugou.com";

    private sealed record PlaylistEntry(RemotePlaylistSummary Summary, string Collection, string? Version);

    public async IAsyncEnumerable<RemotePlaylistCollection> GetUserPlaylistCollectionsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var lists = await WithSessionAsync(ReadPlaylistsAsync, cancellationToken);
        foreach (var (id, name) in new[] { ("liked", "我喜欢"), ("created", "我创建的歌单"), ("followed", "我收藏的歌单") })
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

    private async Task<JsonElement> GetPlaylistPageAsync(KugouSession session, int page, CancellationToken token)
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
        return items;
    }

    private async Task<List<PlaylistEntry>> ReadPlaylistsAsync(KugouSession session, CancellationToken token)
    {
        var lists = new List<PlaylistEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        JsonElement previous = default;
        for (var page = 1; ; page++)
        {
            var entries = await GetPlaylistPageAsync(session, page, token);
            if (page > 1 && JsonElement.DeepEquals(previous, entries))
                throw new ProviderException("Kugou returned a repeated playlist page.");
            previous = entries;
            foreach (var entry in entries.Items())
            {
                if (entry.Number("source") == 2) continue; // Album subscriptions use a different catalogue.
                var owned = entry.Text("list_create_userid") == session.UserId;
                var nativeId = owned ? entry.Text("listid") : entry.Text("list_create_gid", "global_collection_id", "gid");
                if (nativeId is null || nativeId == "0" || entry.Text("name", "specialname") is not { } name) continue;
                var id = owned ? $"cloud:{nativeId}" : $"public:{nativeId}";
                if (!ids.Add(id)) continue;
                var liked = entry.Number("is_def", "is_default") is 1 or 2 || name is "我喜欢" or "我喜欢的音乐";
                var summary = new RemotePlaylistSummary(id, name, entry.Number("song_count", "songcount", "count"))
                {
                    ArtworkUri = KugouTrackMapper.Artwork(entry.Text("pic", "imgurl", "cover", "img"))
                };
                lists.Add(new PlaylistEntry(summary, !owned ? "followed" : liked ? "liked" : "created",
                    entry.Text("list_ver")));
            }
            if (entries.GetArrayLength() < PlaylistPageSize) return lists;
        }
    }

    public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default) =>
        WithSessionAsync((session, ct) => ReadPlaylistAsync(playlistId, session, ct), cancellationToken);

    private async Task<RemotePlaylist?> ReadPlaylistAsync(string id, KugouSession session, CancellationToken token)
    {
        var lists = await ReadPlaylistsAsync(session, token);
        var entry = lists.FirstOrDefault(list => list.Summary.Id == id);
        if (entry is null) return null;

        var list = entry.Summary;
        var owned = entry.Collection != "followed";
        var nativeId = id[(id.IndexOf(':') + 1)..];
        var rows = new List<JsonElement>();
        var fileIds = new HashSet<string>();
        var expected = owned ? list.TrackCount : null;
        var version = owned ? entry.Version : null;
        var complete = true;
        JsonElement previous = default;
        for (var page = 1; ; page++)
        {
            var root = await ReadTracksPageAsync(session, nativeId, owned, page, token);
            var data = root.Field("data");
            var items = data.ValueKind == JsonValueKind.Array ? data :
                data.Field("info", "list", "songs", "lists", "songlist", "items");
            if (items.ValueKind == JsonValueKind.Undefined) items = root.Field("info");
            if (items.ValueKind != JsonValueKind.Array) throw new ProviderException("Missing Kugou playlist tracks.");
            var total = data.Number("total", "total_count", "song_count") ?? root.Number("total", "total_count");
            var currentVersion = data.Text("list_ver") ?? root.Text("list_ver");
            if (total is not null && expected is not null && total != expected ||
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

        var tracks = await MapPlaylistTracksAsync(rows, token);
        if (owned && rows.Count > TrackPageSize && entry.Version is not null)
        {
            var current = (await ReadPlaylistsAsync(session, token)).FirstOrDefault(item => item.Summary.Id == id);
            complete &= current?.Version == version;
        }
        return new RemotePlaylist
        {
            Id = id, ProviderId = ProviderId, Name = list.Name, ArtworkUri = list.ArtworkUri, Tracks = tracks,
            IsComplete = complete && expected == rows.Count && tracks.Count == rows.Count &&
                         tracks.All(track => track.Artists.Count > 0 && track.Duration is not null &&
                                             track.ExternalIds.Any(value => value.Kind == "audio-hash"))
        };
    }

    private Task<JsonElement> ReadTracksPageAsync(KugouSession session, string id, bool owned, int page,
        CancellationToken token)
    {
        if (owned)
            return Api.RequestAsync("v4/get_list_all_file_v3", token, CloudRouter, body: new
            {
                listid = id, userid = session.UserId, type = 0, page, pagesize = TrackPageSize, area_code = 1,
                allplatform = 1, show_cover = 1, token = session.Token
            }, session: session);

        return Api.RequestAsync("pubsongs/v2/get_other_list_file_nofilt", token, session: session, query: new()
        {
            ["global_collection_id"] = id, ["plat"] = "1", ["type"] = "1", ["mode"] = "1",
            ["personal_switch"] = "1", ["area_code"] = "1", ["extend_fields"] = "abtags,hot_cmt,popularization",
            ["begin_idx"] = ((page - 1) * TrackPageSize).ToString(CultureInfo.InvariantCulture),
            ["pagesize"] = TrackPageSize.ToString(CultureInfo.InvariantCulture)
        });
    }

    private async Task<IReadOnlyList<Track>> MapPlaylistTracksAsync(List<JsonElement> rows, CancellationToken token)
    {
        var tracks = rows.Select(KugouTrackMapper.Track).ToArray();
        var missing = new Dictionary<int, string>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (tracks[i] is { Artists.Count: > 0, Duration: not null } && KugouTrackMapper.Hash(rows[i]) is not null &&
                KugouTrackMapper.SongId(rows[i]) is not null)
                continue;
            if ((KugouTrackMapper.SongId(rows[i]) ?? KugouTrackMapper.Hash(rows[i])) is { } key)
                missing[i] = key;
        }
        if (missing.Count > 0)
        {
            var details = await GetDetailsAsync(missing.Values, token);
            foreach (var (index, key) in missing)
            {
                if (!details.TryGetValue(key, out var detail)) continue;
                var original = tracks[index];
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
