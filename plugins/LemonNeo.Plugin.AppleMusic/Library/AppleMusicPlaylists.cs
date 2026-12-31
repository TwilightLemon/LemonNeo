using System.Runtime.CompilerServices;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    public async IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var session = Current;
        await foreach (var playlist in session.Client.GetPlaylistsAsync(cancellationToken))
        {
            if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
            yield return playlist;
        }
    }

    public async Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (playlistId.StartsWith(AppleMusicClient.PublicPrefix, StringComparison.Ordinal))
            return await CatalogClient.GetPublicPlaylistAsync(playlistId, cancellationToken);
        var session = Current;
        var result = await session.Client.GetPlaylistAsync(playlistId, cancellationToken);
        if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
        return result;
    }
}
