using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.Netease.NeteaseJson;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } =
        [new(ProviderId, "song-id")];

    public ExternalMusicId? GetNativePlaylistId(string remoteId) =>
        remoteId.Length > 0 && remoteId.All(char.IsAsciiDigit) ? new(ProviderId, remoteId, "song-id") : null;

    private const string PlaylistEditFailed = "Netease rejected the playlist change.";

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
        CancellationToken cancellationToken = default)
    {
        var (_, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (current != userId) throw new ProviderException("Netease account changed.");
        var result = new List<RemotePlaylistSummary>();
        await foreach (var playlist in GetUserPlaylistsAsync(cancellationToken))
            if (playlist.IsEditable || playlist.IsFavorites) result.Add(playlist);
        return result;
    }

    public async Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var result = await WeapiAsync(userId, "api/playlist/create", new Dictionary<string, object>
        {
            ["name"] = name.Trim(), ["privacy"] = "0", ["type"] = "NORMAL"
        }, cancellationToken);
        if (!TryReadId(result, "id", out var id) &&
            (!result.TryGetProperty("playlist", out var playlist) || !TryReadId(playlist, "id", out id)))
            throw new ProviderException("Netease did not return the created playlist ID.");
        if (!string.IsNullOrWhiteSpace(description))
            await UpdatePlaylistAsync(userId, id, name.Trim(), description.Trim(), cancellationToken);
        return new RemotePlaylistSummary(id, name.Trim(), 0) { IsEditable = true };
    }

    public async Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken);
        await PostFormAsync(userId, "api/playlist/update/name",
            new Dictionary<string, string> { ["id"] = playlistId, ["name"] = name.Trim() },
            cancellationToken, PlaylistEditFailed);
        await PostFormAsync(userId, "api/playlist/desc/update",
            new Dictionary<string, string> { ["id"] = playlistId, ["desc"] = description?.Trim() ?? "" },
            cancellationToken, PlaylistEditFailed);
    }

    public async Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
    {
        await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken);
        await WeapiAsync(userId, "api/playlist/remove",
            new Dictionary<string, object> { ["ids"] = "[" + playlistId + "]" }, cancellationToken);
    }

    public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, recordings, "add", cancellationToken);

    public async Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
        CancellationToken cancellationToken = default)
    {
        var (_, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (current != userId) throw new ProviderException("Netease account changed.");
        ValidatePlaylistId(playlistId);
        // The ID vector covers all tracks even when the detail rows are limited to one.
        using var document = await GetAuthenticatedJsonAsync($"api/v6/playlist/detail?id={playlistId}&n=1", cancellationToken);
        NeteaseApiClient.EnsureApiSuccess(document.RootElement);
        if (!document.RootElement.TryGetProperty("playlist", out var playlist) || playlist.ValueKind != JsonValueKind.Object ||
            ReadString(playlist, "id") != playlistId)
            return PlaylistReorderResult.Conflict;
        if (!Ownership(playlist, userId).Owned) return PlaylistReorderResult.ReadOnly;
        var expected = change.Expected.EntryKeys;
        if (!playlist.TryGetProperty("trackIds", out var ids) || ids.ValueKind != JsonValueKind.Array ||
            ids.GetArrayLength() != expected.Count || ReadInt32(playlist, "trackCount") is { } count && count != expected.Count ||
            !ids.EnumerateArray().Select(row => TryReadId(row, "id", out var id) ? id : null).SequenceEqual(expected))
            return PlaylistReorderResult.Conflict;
        return await PlaylistOrderChange.SubmitAsync(() =>
            PostFormAsync(userId, "api/playlist/manipulate/tracks", new()
            {
                ["op"] = "update", ["pid"] = playlistId,
                ["trackIds"] = JsonSerializer.Serialize(change.OrderedEntryKeys)
            }, cancellationToken, PlaylistEditFailed), cancellationToken);
    }

    public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, recordings, "del", cancellationToken);

    private async Task<RemotePlaylistSummary> RequireOwnedPlaylistAsync(string userId, string playlistId,
        CancellationToken cancellationToken, bool membership = false)
    {
        ValidatePlaylistId(playlistId);
        var (_, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (current != userId) throw new ProviderException("Netease account changed.");
        await foreach (var list in GetUserPlaylistsAsync(cancellationToken))
            if (list.Id == playlistId && (list.IsEditable || membership && list.IsFavorites)) return list;
        throw new ProviderException("This Netease playlist cannot be edited.");
    }

    private async Task ChangeTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings, string operation,
        CancellationToken cancellationToken)
    {
        if (recordings.Count == 0) return;
        var list = await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken, membership: true);
        var ids = recordings.Select(SongIdForWrite).Distinct(StringComparer.Ordinal).ToArray();
        if (list.IsFavorites)
        {
            foreach (var id in ids)
                await PostFormAsync(userId, "api/song/like", new()
                {
                    ["trackId"] = id, ["userid"] = userId, ["like"] = operation == "add" ? "true" : "false"
                }, cancellationToken, PlaylistEditFailed);
            return;
        }
        await PostFormAsync(userId, "api/playlist/manipulate/tracks", new Dictionary<string, string>
        {
            ["op"] = operation,
            ["pid"] = playlistId,
            ["trackIds"] = JsonSerializer.Serialize(ids),
            ["imme"] = "true"
        }, cancellationToken, PlaylistEditFailed);
    }

    private async Task<JsonElement> WeapiAsync(string userId, string path, Dictionary<string, object> payload,
        CancellationToken cancellationToken)
    {
        var account = State;
        var (cookie, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (userId != current || !ReferenceEquals(account, State))
            throw new ProviderException("Netease account changed.");
        var csrf = cookie.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("__csrf=", StringComparison.Ordinal))?[7..];
        if (csrf is not null) payload["csrf_token"] = csrf;
        var (parameters, key) = NeteaseWebCrypto.Encrypt(payload);
        using var document = await Api.RequestJsonAsync("weapi/" + path["api/".Length..], cookie, cancellationToken,
            method: HttpMethod.Post, form: new Dictionary<string, string>
            {
                ["params"] = parameters,
                ["encSecKey"] = key
            });
        var code = ReadInt32(document.RootElement, "code");
        if (IsExpiredSession(code)) await GetCookieAsync(cancellationToken, cookie);
        if (code != 200) throw new ProviderException(PlaylistEditFailed);
        return document.RootElement.Clone();
    }

    private static void ValidatePlaylistId(string playlistId)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || !playlistId.All(char.IsAsciiDigit))
            throw new ProviderException("A Netease playlist id must contain only digits.");
    }

    private static string SongIdForWrite(ExternalMusicIdentity recording)
    {
        var value = recording.GetValue("song-id");
        return recording.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase) &&
               value is { Length: > 0 } && value.All(char.IsAsciiDigit)
            ? value : throw new ProviderException("Missing Netease song ID for the playlist change.");
    }
}
