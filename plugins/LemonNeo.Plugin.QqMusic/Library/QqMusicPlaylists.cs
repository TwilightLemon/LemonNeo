using System.Runtime.CompilerServices;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    public async IAsyncEnumerable<RemotePlaylistCollection> GetUserPlaylistCollectionsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var api = Required(_api);
        var created = await WithSessionAsync(api.GetOwnedPlaylistsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "created",
            "我创建的歌单",
            created.Select(item => item.Summary).ToArray());

        var followed = await WithSessionAsync(api.GetFollowedPlaylistsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "followed",
            "我收藏的歌单",
            followed);

        var followedAlbums = await WithSessionAsync(api.GetFollowedAlbumsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "followed-albums",
            "我收藏的专辑",
            followedAlbums);

        var purchased = await WithSessionAsync(api.GetPurchasedAlbumsAsync, cancellationToken);
        yield return new RemotePlaylistCollection(
            "purchased-albums",
            "我购买的专辑",
            purchased);
    }

    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var collection in GetUserPlaylistCollectionsAsync(cancellationToken))
        foreach (var playlist in collection.Playlists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return playlist;
        }
    }

    public Task<RemotePlaylist?> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default)
    {
        var (kind, remoteId) = ParseRemotePlaylistId(playlistId);
        var api = Required(_api);
        return kind switch
        {
            "playlist" => WithSessionAsync(async (session, ct) =>
            {
                var remote = await api.GetPlaylistAsync(session, remoteId, ct);
                if (remote is null) return null;
                var owned = (await api.GetOwnedPlaylistsAsync(session, ct))
                    .FirstOrDefault(item => item.Summary.Id == remote.Id);
                return owned is null ? remote : remote with
                {
                    IsEditable = owned.Summary.IsEditable && !owned.Summary.IsFavorites,
                    IsFavorites = owned.Summary.IsFavorites
                };
            }, cancellationToken),
            "album" => WithSessionAsync((session, ct) => api.GetAlbumAsync(session, remoteId, ct), cancellationToken),
            _ => throw new ProviderException($"Unsupported QQ Music collection type '{kind}'.")
        };
    }

    internal static (string Kind, string Id) ParseRemotePlaylistId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ProviderException("A QQ Music playlist or album id is required.");

        var separator = value.IndexOf(':');
        var kind = separator < 0 ? "playlist" : value[..separator].ToLowerInvariant();
        var remoteId = separator < 0 ? value : value[(separator + 1)..];
        var valid = kind switch
        {
            "playlist" => remoteId.All(char.IsAsciiDigit),
            "album" => remoteId.All(char.IsAsciiLetterOrDigit),
            _ => false
        };
        if (!valid || remoteId.Length == 0 || remoteId.Length > 128)
            throw new ProviderException(
                "QQ Music ids must use playlist:<numeric-id> or album:<album-mid>.");

        return (kind, remoteId);
    }
}
