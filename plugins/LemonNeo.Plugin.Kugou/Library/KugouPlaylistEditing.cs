using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } =
        [new(ProviderId, "song-id"), new(ProviderId, "audio-hash")];

    public ExternalMusicId? GetNativePlaylistId(string remoteId) =>
        KugouTrackMapper.ValidHash(remoteId) ? new(ProviderId, remoteId, "audio-hash") :
        KugouTrackMapper.ValidId(remoteId) ? new(ProviderId, remoteId, "song-id") : null;

    public Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            return (IReadOnlyList<RemotePlaylistSummary>)(await ReadPlaylistsAsync(session, ct))
                .Where(item => item.Summary.IsEditable || item.Summary.IsFavorites)
                .Select(item => item.Summary).ToArray();
        }, cancellationToken);

    public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var existing = (await ReadPlaylistsAsync(session, ct)).Select(item => item.Summary.Id).ToHashSet();
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var result = await Api.RequestAsync("cloudlist.service/v5/add_list", ct, query: new Dictionary<string, string>
            {
                ["last_time"] = time, ["last_area"] = "gztx", ["userid"] = session.UserId, ["token"] = session.Token
            }, body: new Dictionary<string, object>
            {
                ["userid"] = long.Parse(session.UserId, CultureInfo.InvariantCulture),
                ["token"] = session.Token,
                ["total_ver"] = 0,
                ["name"] = name,
                ["type"] = 0,
                ["source"] = 1,
                ["is_pri"] = 0,
                ["list_create_userid"] = session.UserId,
                ["from_shupinmv"] = 0
            }, session: session);
            ConfirmFeedback(result);
            var data = result.Field("data");
            var id = data.Text("listid", "list_id", "id") ?? data.Field("info").Text("listid", "list_id", "id");
            if (!KugouTrackMapper.ValidId(id))
            {
                var directory = await ReadPlaylistDirectoryAsync(session, ct);
                id = directory.Entries.Where(item => item.Collection == "created" &&
                        !existing.Contains(item.Summary.Id) && item.Summary.Name == name)
                    .Select(item => item.Summary.Id["cloud:".Length..]).FirstOrDefault();
            }
            if (!KugouTrackMapper.ValidId(id) || id is null)
                throw new ProviderException("Kugou did not return the created playlist ID.");
            var playlistId = $"cloud:{id}";
            if (!string.IsNullOrWhiteSpace(description))
            {
                var directory = await ReadPlaylistDirectoryAsync(session, ct);
                if (directory.Entries.FirstOrDefault(item => item.Summary.Id == playlistId) is { } created)
                    await ModifyPlaylistAsync(session, directory, created, name.Trim(), description.Trim(), ct);
            }
            return new RemotePlaylistSummary(playlistId, name.Trim(), 0) { IsEditable = true };
        }, cancellationToken);
    }

    public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var directory = await ReadPlaylistDirectoryAsync(session, ct);
            var entry = directory.Entries.FirstOrDefault(item => item.Summary.Id == playlistId &&
                                                                 item.Collection == "created")
                        ?? throw new ProviderException("Only Kugou playlists you created can be edited.");
            await ModifyPlaylistAsync(session, directory, entry, name.Trim(), description?.Trim() ?? "", ct);
            return true;
        }, cancellationToken);
    }

    public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default) =>
        WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var entry = await EditableEntryAsync(session, playlistId, ct);
            var result = await Api.LegacyPlaylistRequestAsync("/v2/delete_list", new Dictionary<string, object>
            {
                ["listid"] = long.Parse(entry.Summary.Id["cloud:".Length..], CultureInfo.InvariantCulture),
                ["total_ver"] = 0,
                ["type"] = 1
            }, session, ct);
            ConfirmFeedback(result);
            return true;
        }, cancellationToken);

    public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default)
    {
        if (recordings.Count == 0) return Task.CompletedTask;
        return WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var entry = await EditableEntryAsync(session, playlistId, ct, membership: true);
            // Fetch the selected recording's metadata, never the source track's title or an alternative edition.
            var ids = recordings.Select(RecordingId).ToArray();
            var details = await GetDetailsAsync(ids, ct);
            var songs = recordings.Select((recording, i) =>
                SongPayload(recording, details.GetValueOrDefault(ids[i]))).ToArray();
            var nativeId = entry.Summary.Id["cloud:".Length..];
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var result = await Api.RequestAsync("cloudlist.service/v6/add_song", ct, query: new Dictionary<string, string>
            {
                ["last_time"] = time, ["last_area"] = "gztx"
            }, body: new Dictionary<string, object>
            {
                ["userid"] = long.Parse(session.UserId, CultureInfo.InvariantCulture),
                ["token"] = session.Token,
                ["listid"] = nativeId,
                ["list_ver"] = 0,
                ["type"] = 0,
                ["slow_upload"] = 1,
                ["scene"] = "false;null",
                ["data"] = songs
            }, session: session);
            ConfirmFeedback(result);
            return true;
        }, cancellationToken);
    }

    public Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
        CancellationToken cancellationToken = default) =>
        WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var entry = await FindEditableEntryAsync(session, playlistId, ct, membership: true);
            if (entry is null) return PlaylistReorderResult.ReadOnly;
            var expected = change.Expected;
            if (entry.Summary.TrackCount is { } count && count != expected.EntryKeys.Count)
                return PlaylistReorderResult.Conflict;
            // A matching directory version covers the complete file-ID vector from the last sync.
            // Otherwise read only the cloud index, without enriching every song from the catalogue.
            var revision = entry.Version;
            if (expected.Revision is null || revision is null or "0")
            {
                var index = await ReadPlaylistIndexAsync(session, entry, ct);
                if (!index.EntryKeys.SequenceEqual(expected.EntryKeys)) return PlaylistReorderResult.Conflict;
                revision = index.Revision;
            }
            if (expected.Revision is not null && expected.Revision != revision) return PlaylistReorderResult.Conflict;
            if (!long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                throw new ProviderException("Kugou did not provide playlist entry IDs and a version.");
            var data = change.OrderedEntryKeys.Select((key, sort) =>
            {
                if (!long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var fileid) || fileid <= 0)
                    throw new ProviderException("Invalid Kugou playlist entry ID.");
                return new { fileid, sort };
            }).ToArray();
            if (_session?.UserId != userId) throw new ProviderException("Kugou account changed.");
            return await PlaylistOrderChange.SubmitAsync(() => Api.CloudPlaylistRequestAsync("/v1/modify_song_sort", new
            {
                listid = long.Parse(playlistId["cloud:".Length..], CultureInfo.InvariantCulture),
                list_ver = version, type = 0, data
            }, session, ct), ct);
        }, cancellationToken, replayAfterRenewal: false);

    public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default)
    {
        if (recordings.Count == 0) return Task.CompletedTask;
        return WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("Kugou account changed.");
            var entry = await EditableEntryAsync(session, playlistId, ct, membership: true);
            var index = await ReadPlaylistIndexAsync(session, entry, ct);
            var files = new List<long>();
            foreach (var recording in recordings)
                if (index.Find(recording) is { } file && !files.Contains(file)) files.Add(file);
            if (files.Count == 0) return true;
            _ = long.TryParse(entry.Version, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version);
            var result = await Api.RequestAsync("v4/delete_songs", ct, CloudRouter, body: new Dictionary<string, object>
            {
                ["userid"] = long.Parse(session.UserId, CultureInfo.InvariantCulture),
                ["token"] = session.Token,
                ["listid"] = entry.Summary.Id["cloud:".Length..],
                ["list_ver"] = version,
                ["type"] = 0,
                ["data"] = files.Select(file => (object)new Dictionary<string, object> { ["fileid"] = file }).ToArray()
            }, session: session);
            ConfirmFeedback(result);
            return true;
        }, cancellationToken);
    }

    private async Task ModifyPlaylistAsync(KugouSessionState session, PlaylistDirectory directory, PlaylistEntry entry,
        string name, string description, CancellationToken ct)
    {
        _ = long.TryParse(directory.TotalVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalVersion);
        _ = int.TryParse(entry.Sort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort);
        await Api.CloudPlaylistRequestAsync("/v1/modify_list", new Dictionary<string, object>
        {
            ["total_ver"] = totalVersion,
            ["listid"] = long.Parse(entry.Summary.Id["cloud:".Length..], CultureInfo.InvariantCulture),
            ["type"] = 0,
            ["sort"] = sort,
            ["tags"] = entry.Tags ?? "",
            ["intro"] = description,
            ["name"] = name
        }, session, ct);
    }

    private async Task<PlaylistEntry> EditableEntryAsync(KugouSessionState session, string playlistId, CancellationToken ct,
        bool membership = false) =>
        await FindEditableEntryAsync(session, playlistId, ct, membership)
        ?? throw new ProviderException("This Kugou playlist cannot be edited.");

    private async Task<PlaylistEntry?> FindEditableEntryAsync(KugouSessionState session, string playlistId,
        CancellationToken ct, bool membership)
    {
        if (!playlistId.StartsWith("cloud:", StringComparison.Ordinal) ||
            !KugouTrackMapper.ValidId(playlistId["cloud:".Length..]))
            throw new ProviderException("Only Kugou playlists you created can be edited.");
        return (await ReadPlaylistsAsync(session, ct)).FirstOrDefault(item => item.Summary.Id == playlistId &&
            (item.Summary.IsEditable || membership && item.Summary.IsFavorites));
    }

    // A cloud file ID belongs to a single playlist. Never use the song ID in its place.
    private sealed class PlaylistIndex
    {
        public List<string> EntryKeys { get; } = [];
        public string? Revision { get; set; }
        private readonly HashSet<long> _files = [];
        private readonly Dictionary<string, long> _songs = [];
        private readonly Dictionary<string, long> _hashes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hashOnly = new(StringComparer.OrdinalIgnoreCase);
        private bool _hasMissingHashes;

        private static void IndexFile(Dictionary<string, long> index, string key, long file)
        {
            // File IDs are positive. A repeated key cannot address a single occurrence safely.
            if (!index.TryAdd(key, file)) index[key] = 0;
        }

        private static long UniqueFile(long file) => file > 0 ? file :
            throw new ProviderException("More than one Kugou playlist entry matches this recording.");
        public int Count => _files.Count;

        public void Add(JsonElement row)
        {
            if (!long.TryParse(row.Text("fileid", "file_id"), out var file) || file <= 0 || !_files.Add(file))
                throw new ProviderException("Missing or repeated Kugou playlist entry.");
            EntryKeys.Add(file.ToString(CultureInfo.InvariantCulture));
            var song = KugouTrackMapper.SongId(row);
            var hash = KugouTrackMapper.Hash(row);
            if (song is null && hash is null) throw new ProviderException("Missing Kugou recording identity.");
            if (song is not null) IndexFile(_songs, song, file);
            if (hash is not null) IndexFile(_hashes, hash, file);
            else _hasMissingHashes = true;
            if (song is null && hash is not null) _hashOnly.Add(hash);
        }

        public long? Find(ExternalMusicIdentity recording)
        {
            var id = RecordingId(recording);
            if (_songs.TryGetValue(id, out var file) || _hashes.TryGetValue(id, out file)) return UniqueFile(file);
            if (KugouTrackMapper.ValidHash(id))
            {
                if (_hasMissingHashes) throw new ProviderException("Kugou did not return all recording hashes.");
                return null;
            }
            // A different MixSongID with the same hash can denote a different edition.
            if (_hashOnly.Count == 0) return null;
            var hash = recording.GetValue("audio-hash");
            if (!KugouTrackMapper.ValidHash(hash)) throw new ProviderException("Cannot verify this Kugou recording.");
            return _hashOnly.Contains(hash!) && _hashes.TryGetValue(hash!, out file) ? UniqueFile(file) : null;
        }
    }

    private async Task<PlaylistIndex> ReadPlaylistIndexAsync(KugouSessionState session, PlaylistEntry list, CancellationToken ct)
    {
        var index = new PlaylistIndex();
        var expected = list.Summary.TrackCount;
        var version = list.Version;
        for (var page = 1; ; page++)
        {
            var root = await ReadCloudPageAsync(session, list.Summary.Id["cloud:".Length..], page, ct);
            var data = root.Field("data");
            var rows = data.ValueKind == JsonValueKind.Array ? data : data.Field("info", "list", "songs", "lists", "songlist", "items");
            if (rows.ValueKind == JsonValueKind.Undefined) rows = root.Field("info");
            var total = data.Number("total", "total_count", "song_count") ?? root.Number("total", "total_count");
            var info = data.Field("list_info");
            var current = data.Text("list_ver") ?? root.Text("list_ver") ?? info.Text("list_ver");
            var returnedId = data.Text("listid") ?? info.Text("listid");
            if (returnedId is not null && $"cloud:{returnedId}" != list.Summary.Id ||
                rows.ValueKind != JsonValueKind.Array || total is not null && expected is not null && total != expected ||
                current is not null && version is not null && current != version)
                throw new ProviderException("Incomplete Kugou playlist.");
            version ??= current;
            expected ??= total;
            foreach (var row in rows.Items()) index.Add(row);
            if (expected is null || index.Count > expected || index.Count == 0 && total != 0 ||
                rows.GetArrayLength() == 0 && index.Count != expected)
                throw new ProviderException("Could not verify Kugou playlist.");
            if (index.Count != expected) continue;
            if (page > 1)
            {
                var latest = await EditableEntryAsync(session, list.Summary.Id, ct, membership: true);
                if (latest.Summary.Id != list.Summary.Id || latest.Version != list.Version ||
                    latest.Summary.TrackCount is { } count && count != index.Count)
                    throw new ProviderException("Kugou playlist changed during pagination.");
            }
            index.Revision = version;
            return index;
        }
    }

    private static string RecordingId(ExternalMusicIdentity recording)
    {
        var song = recording.GetValue("song-id");
        var hash = recording.GetValue("audio-hash");
        if (!recording.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase) ||
            song is not null && !KugouTrackMapper.ValidId(song) ||
            hash is not null && !KugouTrackMapper.ValidHash(hash))
            throw new ProviderException("Invalid Kugou recording.");
        return song ?? hash ?? throw new ProviderException("Missing Kugou recording ID.");
    }

    private static Dictionary<string, object> SongPayload(ExternalMusicIdentity recording, Track? track)
    {
        var identity = track?.ExternalIdentities.FirstOrDefault(group =>
            group.Namespace == ProviderId &&
            (recording.GetValue("song-id") is not { } song || group.GetValue("song-id") == song) &&
            (recording.GetValue("audio-hash") is not { } audioHash ||
             string.Equals(group.GetValue("audio-hash"), audioHash, StringComparison.OrdinalIgnoreCase)));
        var hash = identity?.GetValue("audio-hash");
        if (track is null || !KugouTrackMapper.ValidHash(hash))
            throw new ProviderException("Could not verify the selected Kugou recording.");
        _ = long.TryParse(identity?.GetValue("song-id"), NumberStyles.None, CultureInfo.InvariantCulture, out var songId);
        var albumId = 0L;
        if (track.Album?.Id is { } album && album.ProviderId == ProviderId)
            _ = long.TryParse(album.RemoteId, NumberStyles.None, CultureInfo.InvariantCulture, out albumId);
        return new Dictionary<string, object>
        {
            ["number"] = 1, ["name"] = track.Title, ["hash"] = hash!, ["size"] = 0, ["sort"] = 0,
            ["timelen"] = (long)(track.Duration?.TotalMilliseconds ?? 0), ["bitrate"] = 0,
            ["album_id"] = albumId, ["mixsongid"] = songId
        };
    }
}
