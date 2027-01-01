using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;
using static LemonNeo.Plugin.QqMusic.QqMusicTrackMapper;

namespace LemonNeo.Plugin.QqMusic;

internal sealed record QqOwnedPlaylist(RemotePlaylistSummary Summary, string DirectoryId);

public sealed partial class QqMusicUserPlugin
{
    public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } =
        [new(ProviderId, "song-mid"), new(ProviderId, "song-id")];

    public ExternalMusicId? GetNativePlaylistId(string remoteId) =>
        string.IsNullOrWhiteSpace(remoteId) ? null :
            new(ProviderId, remoteId, remoteId.All(char.IsAsciiDigit) ? "song-id" : "song-mid");

    public Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
        CancellationToken cancellationToken = default) =>
        OwnedAccountAsync(userId, async (api, session, ct) => (IReadOnlyList<RemotePlaylistSummary>)
            (await api.GetOwnedPlaylistsAsync(session, ct))
            .Where(item => item.Summary.IsEditable || item.Summary.IsFavorites)
            .Select(item => item.Summary).ToArray(), cancellationToken);

    public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return OwnedAccountAsync(userId, async (api, session, ct) =>
        {
            var created = await api.CreatePlaylistAsync(session, name.Trim(), ct);
            if (!string.IsNullOrWhiteSpace(description))
                await api.UpdatePlaylistAsync(session, created.Id, name.Trim(), description.Trim(), ct);
            return created;
        }, cancellationToken);
    }

    public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return OwnedAccountAsync(userId, async (api, session, ct) =>
        {
            await api.UpdatePlaylistAsync(session, playlistId, name.Trim(), description?.Trim() ?? "", ct);
            return true;
        }, cancellationToken);
    }

    public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default) =>
        OwnedAccountAsync(userId, async (api, session, ct) =>
        {
            await api.DeletePlaylistAsync(session, playlistId, ct);
            return true;
        }, cancellationToken);

    public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, recordings, add: true, cancellationToken);

    public Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
        CancellationToken cancellationToken = default) =>
        OwnedAccountAsync(userId, (api, session, ct) =>
            api.ReorderTracksAsync(session, playlistId, change, ct), cancellationToken);

    public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, recordings, add: false, cancellationToken);

    private Task ChangeTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings, bool add,
        CancellationToken cancellationToken)
    {
        if (recordings.Count == 0) return Task.CompletedTask;
        return OwnedAccountAsync(userId, async (api, session, ct) =>
        {
            await api.ChangePlaylistTracksAsync(session, playlistId, recordings, add, ct);
            return true;
        }, cancellationToken);
    }

    private async Task<T> OwnedAccountAsync<T>(string userId,
        Func<QqMusicApiClient, QqMusicCredentials, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var api = Required(_api);
        return await WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId) throw new ProviderException("QQ Music account changed.");
            return await operation(api, session, ct);
        }, cancellationToken);
    }
}

internal sealed partial class QqMusicApiClient
{
    private static bool IsFavoritesName(string name) => name is "我喜欢" or "我喜欢的音乐" or "喜欢的音乐";

    // The asset API, unlike the web profile, returns the directory id required by playlist writes.
    internal async Task<IReadOnlyList<QqOwnedPlaylist>> GetOwnedPlaylistsAsync(QqMusicCredentials session,
        CancellationToken ct)
    {
        var data = await CallAsync("music.musicasset.PlaylistBaseRead", "GetPlaylistByUin",
            new { uin = session.UserId }, ct, session.Cookie, session.UserId);
        EnsureRpcStatus(data, "GetPlaylistByUin", required: false);
        if (!TryGetArray(data, out var rows, "v_playlist") &&
            !(TryGetObject(data, out var nested, "data") && TryGetArray(nested, out rows, "v_playlist")))
            throw new ProviderException("QQ Music returned no created playlist collection.");
        var result = new List<QqOwnedPlaylist>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var tid = ReadFirstString(row, "tid", "id", "dissid");
            var dirid = ReadFirstString(row, "dirId", "dirid");
            var name = ReadFirstString(row, "dirName", "dissname", "title", "name");
            if (tid is null || !tid.All(char.IsAsciiDigit) || dirid is null || !dirid.All(char.IsAsciiDigit) ||
                string.IsNullOrWhiteSpace(name)) continue;
            result.Add(new QqOwnedPlaylist(new RemotePlaylistSummary($"playlist:{tid}", name,
                ReadInt32(row, "songNum") ?? ReadInt32(row, "songnum") ?? ReadTrackCount(row))
            {
                ArtworkUri = ParseHttpsUri(ReadFirstString(row, "picUrl", "picurl", "logo", "cover")),
                IsEditable = dirid != "201" && !IsFavoritesName(name),
                IsFavorites = dirid == "201"
            }, dirid));
        }
        return result;
    }

    internal async Task<RemotePlaylistSummary> CreatePlaylistAsync(QqMusicCredentials session, string name,
        CancellationToken ct)
    {
        var result = await WritePlaylistAsync(session, "music.musicasset.PlaylistBaseWrite", "AddPlaylist",
            new { dirName = name }, ct);
        JsonElement payload = result;
        if (TryGetObject(result, out var data, "data"))
        {
            payload = data;
            if (TryGetObject(data, out var nested, "result")) payload = nested;
        }
        else if (TryGetObject(result, out var direct, "result")) payload = direct;
        var tid = ReadInt64(payload, "tid") ?? ReadInt64(payload, "id");
        if (tid is not > 0) throw new ProviderException("QQ Music did not return the created playlist ID.");
        return new RemotePlaylistSummary($"playlist:{tid.Value.ToString(CultureInfo.InvariantCulture)}",
            ReadString(payload, "dirName") ?? name, 0) { IsEditable = true };
    }

    internal async Task UpdatePlaylistAsync(QqMusicCredentials session, string playlistId, string name,
        string description, CancellationToken ct)
    {
        var owned = await EditablePlaylistAsync(session, playlistId, ct);
        await WritePlaylistAsync(session, "music.musicasset.PlaylistBaseWrite", "EditPlaylist", new
        {
            dirId = long.Parse(owned.DirectoryId, CultureInfo.InvariantCulture),
            mask = 15,
            dirNewName = name,
            dirNewDesc = description,
            dirNewPicUrl = "",
            dirNewtaglist = ""
        }, ct);
    }

    internal async Task DeletePlaylistAsync(QqMusicCredentials session, string playlistId, CancellationToken ct)
    {
        var owned = await EditablePlaylistAsync(session, playlistId, ct);
        await WritePlaylistAsync(session, "music.musicasset.PlaylistBaseWrite", "DelPlaylist", new
        {
            dirId = long.Parse(owned.DirectoryId, CultureInfo.InvariantCulture)
        }, ct);
    }

    internal async Task<PlaylistReorderResult> ReorderTracksAsync(QqMusicCredentials session, string playlistId,
        PlaylistOrderChange change, CancellationToken ct)
    {
        var owned = await FindEditablePlaylistAsync(session, playlistId, ct, membership: true);
        if (owned is null) return PlaylistReorderResult.ReadOnly;
        var id = owned.Summary.Id["playlist:".Length..];
        var entries = new Dictionary<string, (long Id, int Type)>(StringComparer.Ordinal);
        var playlist = await GetPlaylistAsync(session, id, ct, entries);
        if (playlist is null || !change.Expected.MatchesPlaylist(playlist) ||
            owned.Summary.TrackCount is { } count && count != playlist.Tracks.Count)
            return PlaylistReorderResult.Conflict;

        // SeqSonglist replaces the order of the whole list. Never submit only the moved rows.
        var pairs = change.OrderedEntryKeys.Select(key => entries[key]).Select(song => new
        {
            songId = song.Id,
            songType = song.Type switch { 0 or 1 => 0, 5 or 111 or 112 or 113 => song.Type, _ => 1 }
        }).ToArray();
        return await PlaylistOrderChange.SubmitAsync(() =>
            WritePlaylistAsync(session, "music.musicasset.PlaylistDetailWrite", "SeqSonglist", new
            {
                dirId = long.Parse(owned.DirectoryId, CultureInfo.InvariantCulture),
                tid = long.Parse(id, CultureInfo.InvariantCulture),
                v_songPair = pairs
            }, ct), ct);
    }

    internal async Task ChangePlaylistTracksAsync(QqMusicCredentials session, string playlistId,
        IReadOnlyList<ExternalMusicIdentity> recordings, bool add, CancellationToken ct)
    {
        var owned = await EditablePlaylistAsync(session, playlistId, ct, membership: true);
        if (owned.Summary.IsFavorites)
        {
            await ChangeFavoritesAsync(session, owned, recordings, add, ct);
            return;
        }

        var tid = long.Parse(owned.Summary.Id["playlist:".Length..], CultureInfo.InvariantCulture);
        var infos = new List<object>(recordings.Count);
        foreach (var recording in recordings)
        {
            var songId = await ResolveSongIdAsync(session, recording, ct);
            infos.Add(new { songId, songType = 0 });
        }
        await WritePlaylistAsync(session, "music.musicasset.PlaylistDetailWrite",
            add ? "AddSonglist" : "DelSonglist", new
            {
                dirId = long.Parse(owned.DirectoryId, CultureInfo.InvariantCulture),
                tid,
                dirName = owned.Summary.Name,
                bFmtUtf8 = true,
                v_songInfo = infos
            }, ct);
    }

    private async Task<QqOwnedPlaylist> EditablePlaylistAsync(QqMusicCredentials session, string playlistId,
        CancellationToken ct, bool membership = false) =>
        await FindEditablePlaylistAsync(session, playlistId, ct, membership)
        ?? throw new ProviderException("Only QQ Music playlists you created can be edited.");

    private async Task<QqOwnedPlaylist?> FindEditablePlaylistAsync(QqMusicCredentials session, string playlistId,
        CancellationToken ct, bool membership)
    {
        var (kind, id) = QqMusicUserPlugin.ParseRemotePlaylistId(playlistId);
        if (kind != "playlist") throw new ProviderException("QQ Music albums cannot be edited.");
        return (await GetOwnedPlaylistsAsync(session, ct)).FirstOrDefault(item =>
            item.Summary.Id == $"playlist:{id}" && (item.Summary.IsEditable || membership && item.Summary.IsFavorites));
    }

    private Task<JsonElement> WritePlaylistAsync(QqMusicCredentials session, string module, string method,
        object parameters, CancellationToken ct)
    {
        var (key, type) = QqMusicUserPlugin.FeedbackLogin(session);
        return CallAsync(module, method, parameters, ct, session.Cookie, session.UserId, type,
            responseKey: "req_0", musicKey: key);
    }
}
