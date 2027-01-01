using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } =
    [
        new(MusicIdNamespaces.AppleMusic, "catalog-song-id"),
        new(MusicIdNamespaces.AppleMusic, "library-song-id")
    ];

    public ExternalMusicId? GetNativePlaylistId(string remoteId) =>
        AppleMusicClient.NativeSongId(remoteId);

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
        CancellationToken cancellationToken = default)
    {
        var session = RequireAccount(userId);
        var result = await session.Client.GetPlaylistsAsync(cancellationToken)
            .Where(p => p.IsEditable || p.IsFavorites).ToArrayAsync(cancellationToken);
        if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
        return result;
    }

    private Session RequireAccount(string userId)
    {
        var session = Current;
        if (string.IsNullOrWhiteSpace(userId) || session.State.UserId != userId)
            throw new ProviderException("Sign in to the Apple Music account that owns this playlist.");
        return session;
    }

    // Serialize mutations with sign-in and sign-out. Check the account after acquiring the gate.
    private async Task<T> EditAsync<T>(string userId, Func<AppleMusicClient, Task<T>> operation, CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct);
        try { return await operation(RequireAccount(userId).Client); }
        finally { _sessionGate.Release(); }
    }

    private Task EditAsync(string userId, Func<AppleMusicClient, Task> operation, CancellationToken ct) =>
        EditAsync(userId, async client =>
        {
            await operation(client);
            return true;
        }, ct);

    public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.CreatePlaylistAsync(name, description, cancellationToken), cancellationToken);

    public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.ChangePlaylistAsync(playlistId, name, description, delete: false, cancellationToken), cancellationToken);

    public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.ChangePlaylistAsync(playlistId, null, null, delete: true, cancellationToken), cancellationToken);

    public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.ChangeTracksAsync(playlistId, recordings, add: true, cancellationToken), cancellationToken);

    public Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
        CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.ReorderTracksAsync(playlistId, change, cancellationToken), cancellationToken);

    public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        EditAsync(userId, api => api.ChangeTracksAsync(playlistId, recordings, add: false, cancellationToken), cancellationToken);
}

internal sealed partial class AppleMusicClient
{
    internal static ExternalMusicId? NativeSongId(string id)
    {
        if (!ValidId(id)) return null;
        if (id.StartsWith("i.", StringComparison.Ordinal) && id.Length > 2)
            return new ExternalMusicId(Apple, id, "library-song-id");
        return id.All(char.IsAsciiDigit) ? new ExternalMusicId(Apple, id, "catalog-song-id") : null;
    }

    private static object PlaylistBody(string? name, string? description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new { attributes = new { name = name.Trim(), description = description?.Trim() ?? "" } };
    }

    internal async Task<RemotePlaylistSummary> CreatePlaylistAsync(string name, string? description, CancellationToken ct)
    {
        using var response = await player.SendAsync(HttpMethod.Post, Playlists, userToken, storefront, ct,
            PlaylistBody(name, description));
        var page = await ReadAsync<Page>(response, ct);
        if (page.Data is not [{ } item] || !ValidId(item.Id) || item.Type != "library-playlists")
            throw InvalidResponse();
        // The host will reopen the new playlist and check ownership before linking it.
        return new RemotePlaylistSummary(item.Id, item.Attributes?.Name ?? name.Trim(), 0) { IsEditable = CanEdit(item) };
    }

    internal async Task ChangePlaylistAsync(string id, string? name, string? description, bool delete, CancellationToken ct)
    {
        var item = await GetLibraryPlaylistAsync(id, ct);
        if (item is null || !CanEdit(item) || delete && item.Attributes?.CanDelete == false)
            throw ReadOnly();
        await WriteAsync(delete ? HttpMethod.Delete : HttpMethod.Patch, LibraryPlaylist(id),
            delete ? null : PlaylistBody(name, description), ct);
    }

    private static ProviderException ReadOnly() => new("This Apple Music playlist cannot be changed.");

    internal async Task<PlaylistReorderResult> ReorderTracksAsync(string id, PlaylistOrderChange change, CancellationToken ct)
    {
        // Use the original resource kind even when a library item also has a catalog match.
        var playlist = await GetLibraryPlaylistAsync(id, ct, "&include=tracks");
        if (playlist is null || !CanReorder(playlist)) return PlaylistReorderResult.ReadOnly;
        var keys = change.Expected.EntryKeys;
        if (playlist.Attributes?.TrackCount is { } count && count != keys.Count) return PlaylistReorderResult.Conflict;
        var entries = new Dictionary<string, Resource>(StringComparer.Ordinal);
        await foreach (var item in ReadAllAsync(new Uri($"{LibraryPlaylist(id)}/tracks"), ct, playlist.Relationships?.Tracks))
        {
            if (entries.Count >= keys.Count || keys[entries.Count] != EntryKey(item)) return PlaylistReorderResult.Conflict;
            entries.Add(EntryKey(item), item);
        }
        if (entries.Count != keys.Count) return PlaylistReorderResult.Conflict;
        var data = change.OrderedEntryKeys.Select(key => entries[key]).Select(item => new { id = item.Id, type = item.Type }).ToArray();
        var denied = false;
        var result = await PlaylistOrderChange.SubmitAsync(async () =>
        {
            using var response = await player.SendAsync(HttpMethod.Put, new Uri($"{LibraryPlaylist(id)}/tracks"),
                userToken, storefront, ct, new { data });
            if (response.StatusCode == HttpStatusCode.Forbidden) denied = true;
            else await ConfirmWriteAsync(response, ct);
        }, ct);
        return denied ? PlaylistReorderResult.ReadOnly : result;
    }

    private sealed record Song(string? Catalog, string? Library)
    {
        public string Id => Catalog ?? Library!;
        public string Type => Catalog is null ? "library-songs" : "songs";

        public static Song From(ExternalMusicIdentity identity)
        {
            var catalog = identity.GetValue("catalog-song-id");
            var library = identity.GetValue("library-song-id");
            if (!identity.Namespace.Equals(Apple, StringComparison.OrdinalIgnoreCase) ||
                catalog is null && library is null ||
                catalog is not null && NativeSongId(catalog)?.Kind != "catalog-song-id" ||
                library is not null && NativeSongId(library)?.Kind != "library-song-id")
                throw new ProviderException("A valid Apple Music song ID is required.");
            return new Song(catalog, library);
        }
    }

    internal async Task ChangeTracksAsync(string id, IReadOnlyList<ExternalMusicIdentity> recordings,
        bool add, CancellationToken ct)
    {
        var requested = recordings.Select(Song.From).Distinct().ToArray();
        if (requested.Length == 0) return;
        // The host already checked membership against the mirror. Appending only needs current
        // permissions. Removal still has to resolve the actual library entry and detect duplicates.
        bool favorites;
        IEnumerable<Track> tracks;
        if (add)
        {
            var details = await GetLibraryPlaylistAsync(id, ct);
            if (details is null || !(CanEdit(details) || IsFavorites(details))) throw ReadOnly();
            favorites = IsFavorites(details);
            tracks = (details.Relationships?.Tracks?.Data ?? []).Select(ToTrack);
        }
        else
        {
            var playlist = await GetPlaylistAsync(id, ct, includeLinks: false);
            if (playlist is null || !(playlist.IsEditable || playlist.IsFavorites)) throw ReadOnly();
            favorites = playlist.IsFavorites;
            tracks = playlist.Tracks;
        }

        // The remote list may have changed after the host last synced. Match the actual
        // members and validate the entire batch before sending the first mutation.
        var members = tracks.SelectMany(t => t.ExternalIdentities)
            .Where(g => g.GetValue("library-song-id") != null || g.GetValue("catalog-song-id") != null)
            .Select(Song.From).ToArray();
        var byLibrary = members.Where(s => s.Library != null).ToLookup(s => s.Library);
        var byCatalog = members.Where(s => s.Catalog != null).ToLookup(s => s.Catalog);
        var changes = new List<Song>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var song in requested)
        {
            if (add)
            {
                if (byLibrary.Contains(song.Library) || byCatalog.Contains(song.Catalog) ||
                    song.Catalog is not null && seen.Contains(song.Catalog) ||
                    song.Library is not null && seen.Contains(song.Library)) continue;
                if (song.Catalog is not null) seen.Add(song.Catalog);
                if (song.Library is not null) seen.Add(song.Library);
                changes.Add(song);
                continue;
            }

            // Apple removes every occurrence addressed by a library ID. Never guess
            // between copies, or fall back to another library entry on an ID mismatch.
            var matches = (song.Library is null ? byCatalog[song.Catalog] : byLibrary[song.Library]).Take(2).ToArray();
            if (matches is not [var member] ||
                song.Catalog is not null && member.Catalog != song.Catalog ||
                !favorites && member.Library is null ||
                favorites && member.Catalog is not null && byCatalog[member.Catalog].Count() > 1)
                throw new ProviderException("Apple Music playlist membership changed or is ambiguous. Sync the playlist first.");
            if (seen.Add(member.Library ?? member.Id)) changes.Add(member);
        }

        var completed = 0;
        async Task SendBatchAsync(HttpMethod method, Uri url, object? body)
        {
            try
            {
                await WriteAsync(method, url, body, ct);
                completed++;
            }
            catch (Exception e) when (completed > 0 && !ct.IsCancellationRequested &&
                                      e is ProviderException or HttpRequestException or TaskCanceledException)
            {
                throw new ProviderException("Apple Music accepted only part of the update. Sync before retrying.", e);
            }
        }

        foreach (var batch in changes.Chunk(100))
        {
            if (favorites)
            {
                foreach (var group in batch.GroupBy(s => s.Type))
                {
                    var url = new Uri(WebPlayer.Api, $"favorites?ids[{group.Key}]={string.Join(',', group.Select(s => s.Id))}");
                    await SendBatchAsync(add ? HttpMethod.Post : HttpMethod.Delete, url, null);
                }
            }
            else if (add)
            {
                var data = batch.Select(song => new { id = song.Id, type = song.Type }).ToArray();
                await SendBatchAsync(HttpMethod.Post, new Uri($"{LibraryPlaylist(id)}/tracks"), new { data });
            }
            else
            {
                var ids = string.Join(',', batch.Select(song => song.Library));
                var url = new Uri($"{LibraryPlaylist(id)}/tracks?ids[library-songs]={ids}&mode=all");
                await SendBatchAsync(HttpMethod.Delete, url, null);
            }
        }
    }

    private async Task WriteAsync(HttpMethod method, Uri url, object? body, CancellationToken ct)
    {
        using var response = await player.SendAsync(method, url, userToken, storefront, ct, body);
        await ConfirmWriteAsync(response, ct);
    }

    private static async Task ConfirmWriteAsync(HttpResponseMessage response, CancellationToken ct)
    {
        EnsureSuccess(response);
        if (response.StatusCode == HttpStatusCode.NoContent) return;
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array &&
                errors.GetArrayLength() > 0)
                throw new ProviderException("Apple Music did not confirm the playlist change. Sync to check its contents.");
        }
        catch (JsonException) { throw InvalidResponse(); }
    }
}
