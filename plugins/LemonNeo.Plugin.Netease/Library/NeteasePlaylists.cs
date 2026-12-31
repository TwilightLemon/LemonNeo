using System.Runtime.CompilerServices;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.Netease.NeteaseApiClient;
using static LemonNeo.Plugin.Netease.NeteaseJson;
using static LemonNeo.Plugin.Netease.NeteaseTrackMapper;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    // Request sizes, not total import limits. Keep song-detail URLs below common proxy limits.
    private const int PlaylistPageSize = 100;
    private const int TrackBatchSize = 100;

    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (_, userId) = await RequiredAuthenticationAsync(cancellationToken);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = await GetAuthenticatedJsonAsync(
                $"api/user/playlist/?offset={offset}&limit={PlaylistPageSize}&uid={Uri.EscapeDataString(userId)}",
                cancellationToken);
            EnsureApiSuccess(document.RootElement);
            if (!document.RootElement.TryGetProperty("playlist", out var playlists) ||
                playlists.ValueKind != JsonValueKind.Array)
                throw new ProviderException("Netease returned no playlist collection.");

            var previousCount = seen.Count;
            foreach (var playlist in playlists.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadId(playlist, "id", out var id) || !seen.Add(id)) continue;
                var (owned, favorites) = Ownership(playlist, userId);
                yield return new RemotePlaylistSummary(id, ReadString(playlist, "name") ?? id,
                    ReadInt32(playlist, "trackCount"))
                {
                    ArtworkUri = TryCreateAvatarUri(ReadString(playlist, "coverImgUrl")),
                    IsEditable = owned && !favorites,
                    IsFavorites = favorites
                };
            }

            var count = playlists.GetArrayLength();
            var hasMore = document.RootElement.TryGetProperty("more", out var more)
                && more.ValueKind is JsonValueKind.True or JsonValueKind.False ? more.GetBoolean() : (bool?)null;
            if (hasMore == false || (hasMore is null && count < PlaylistPageSize)) yield break;
            if (count == 0 || seen.Count == previousCount)
                throw new ProviderException("Netease playlist pagination made no progress. Please retry the import.");
            offset = checked(offset + count);
        }
    }

    public async Task<RemotePlaylist?> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || !playlistId.All(char.IsAsciiDigit))
            throw new ProviderException("A Netease playlist id must contain only digits.");

        using var document = await GetAuthenticatedJsonAsync(
            $"api/v6/playlist/detail?id={playlistId}&n={TrackBatchSize}",
            cancellationToken);
        EnsureApiSuccess(document.RootElement);
        if (!document.RootElement.TryGetProperty("playlist", out var playlist) ||
            playlist.ValueKind != JsonValueKind.Object)
            return null;

        var tracks = new List<Track>();
        var isComplete = false;
        if (playlist.TryGetProperty("tracks", out var values) && values.ValueKind == JsonValueKind.Array)
            foreach (var value in values.EnumerateArray())
                if (TryMapTrack(value) is { } track)
                    tracks.Add(track);

        // The detail endpoint can truncate tracks even for authenticated users. trackIds is the
        // authoritative ordered collection; resolve missing details in batches and preserve its order.
        if (playlist.TryGetProperty("trackIds", out var trackIds) && trackIds.ValueKind == JsonValueKind.Array)
        {
            var ids = trackIds.EnumerateArray()
                .Select(value => TryReadId(value, "id", out var id) ? id : null)
                .OfType<string>().ToArray();
            var byId = tracks.DistinctBy(track => track.Id.RemoteId)
                .ToDictionary(track => track.Id.RemoteId, StringComparer.Ordinal);
            foreach (var batch in ids.Where(id => !byId.ContainsKey(id)).Distinct().Chunk(TrackBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requestValue = Uri.EscapeDataString("[" + string.Join(",", batch.Select(id => $"{{\"id\":{id}}}")) + "]");
                using var details = await GetAuthenticatedJsonAsync($"api/v3/song/detail?c={requestValue}", cancellationToken);
                EnsureApiSuccess(details.RootElement);
                if (!details.RootElement.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
                    throw new ProviderException("Netease returned no song collection.");
                foreach (var song in songs.EnumerateArray())
                    if (TryMapTrack(song) is { } track) byId[track.Id.RemoteId] = track;
            }

            // Removed or unavailable songs may legitimately be absent from song/detail.
            tracks = ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            var trackCount = ReadInt32(playlist, "trackCount");
            isComplete = ids.Length == trackIds.GetArrayLength() && tracks.Count == ids.Length &&
                         (trackCount is null || trackCount == ids.Length);
        }
        else if (ReadInt32(playlist, "trackCount") is { } total && total > tracks.Count)
        {
            throw new ProviderException("Netease returned an incomplete playlist without track ids. Please retry the import.");
        }
        else
        {
            isComplete = ReadInt32(playlist, "trackCount") is { } count && count == tracks.Count &&
                         playlist.TryGetProperty("tracks", out var allTracks) &&
                         allTracks.ValueKind == JsonValueKind.Array && allTracks.GetArrayLength() == tracks.Count;
        }

        var (_, accountId) = await RequiredAuthenticationAsync(cancellationToken);
        var (ownedPlaylist, favoritesPlaylist) = Ownership(playlist, accountId);
        return new RemotePlaylist
        {
            Id = ReadString(playlist, "id") ?? playlistId,
            ProviderId = ProviderId,
            Name = ReadString(playlist, "name") ?? playlistId,
            Description = ReadString(playlist, "description"),
            ArtworkUri = TryCreateAvatarUri(ReadString(playlist, "coverImgUrl")),
            IsComplete = isComplete,
            IsEditable = ownedPlaylist && !favoritesPlaylist,
            IsFavorites = favoritesPlaylist,
            Tracks = tracks
        };
    }

    private static (bool Owned, bool Favorites) Ownership(JsonElement playlist, string userId)
    {
        var owner = ReadString(playlist, "userId");
        if (owner is null && playlist.TryGetProperty("creator", out var creator) && creator.ValueKind == JsonValueKind.Object)
            owner = ReadString(creator, "userId");
        var owned = owner == userId;
        // specialType 5 is the personal "liked music" list, whose membership is the like API.
        return (owned, owned && ReadInt32(playlist, "specialType") == 5);
    }
}
