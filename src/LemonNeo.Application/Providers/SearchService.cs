using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Providers;

public sealed record PlaylistSearchResult(string ProviderId, RemotePlaylistSummary Playlist);

public sealed record OnlineSearchResult(
    IReadOnlyList<Track> Tracks,
    IReadOnlyList<Album> Albums,
    IReadOnlyList<Artist> Artists,
    IReadOnlyList<string> FailedSources)
{
    public bool AllSourcesFailed { get; init; }
    public IReadOnlyDictionary<string, int> NextPages { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<PlaylistSearchResult> Playlists { get; init; } = [];
}

public sealed class SearchService(IProviderRegistry registry, IPlaybackSourceProviderRegistry playbackSources,
    ILogger<SearchService> logger)
{
    public IReadOnlyList<string> GetNamespaces(IMusicProvider provider)
    {
        if (provider is not ISearchProvider search) return [];
        try
        {
            return search.SearchNamespaces.Where(ns => !string.IsNullOrWhiteSpace(ns))
                .Select(ns => ns.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            logger.LogWarning(error, "Could not read search namespaces from {Provider}", provider.Id);
            return [];
        }
    }

    public static bool Supports(IMusicProvider provider, SearchKind kind) => kind switch
    {
        SearchKind.Track => provider is ISearchProvider,
        SearchKind.Playlist => provider is IPlaylistSearchProvider,
        _ => provider is ICatalogProvider
    };

    public async Task<OnlineSearchResult> SearchOnlineAsync(string keyword, SearchKind kind, string? providerId,
        string? sourceNamespace, CancellationToken cancellationToken = default, OnlineSearchResult? previous = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var providers = registry.Providers.Where(provider =>
            (previous is null || previous.NextPages.ContainsKey(provider.Id)) &&
            (providerId is null || string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase)) &&
            Supports(provider, kind) &&
            (sourceNamespace is null || SupportsNamespace(provider, sourceNamespace)));
        var batches = await Task.WhenAll(providers.Select(async provider =>
        {
            var page = previous?.NextPages[provider.Id] ?? 1;
            try
            {
                var request = new SearchRequest(keyword, (provider as IPagedSearchProvider)?.SearchPageSize ?? 50,
                    sourceNamespace) { Page = page };
                var batch = kind switch
                {
                    SearchKind.Playlist => new OnlineSearchResult([], [], [], [])
                    {
                        Playlists = (await ((IPlaylistSearchProvider)provider).SearchPlaylistsAsync(request, cancellationToken))
                            .Select(list => new PlaylistSearchResult(provider.Id, list)).ToArray()
                    },
                    SearchKind.Album => new OnlineSearchResult([], await ((ICatalogProvider)provider)
                        .SearchAlbumsAsync(request, cancellationToken), [], []),
                    SearchKind.Artist => new OnlineSearchResult([], [], await ((ICatalogProvider)provider)
                        .SearchArtistsAsync(request, cancellationToken), []),
                    _ => new OnlineSearchResult((await SearchTracksAsync((ISearchProvider)provider, request,
                        cancellationToken)).Tracks, [], [], [])
                };
                var count = batch.Tracks.Count + batch.Artists.Count + batch.Albums.Count + batch.Playlists.Count;
                var more = provider is IPagedSearchProvider paged && paged.HasMoreSearchResults(kind, request, count) &&
                           (previous is null || ContainsNewResults(batch, previous));
                return (provider.Id, Batch: batch, Next: more ? page + 1 : 0);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return (provider.Id, Batch: new OnlineSearchResult([], [], [], [provider.Descriptor.Name]),
                    Next: provider is IPagedSearchProvider ? page : 0);
            }
        }));
        cancellationToken.ThrowIfCancellationRequested();
        var results = batches.Select(b => b.Batch).ToList();
        if (previous is not null) results.Insert(0, previous);
        return new OnlineSearchResult(
            results.SelectMany(result => result.Tracks).DistinctBy(track => track.Id).ToArray(),
            results.SelectMany(result => result.Albums).DistinctBy(album => album.Id).ToArray(),
            results.SelectMany(result => result.Artists).DistinctBy(artist => artist.Id).ToArray(),
            batches.SelectMany(result => result.Batch.FailedSources).ToArray())
        {
            NextPages = batches.Where(b => b.Next > 0).ToDictionary(b => b.Id, b => b.Next, StringComparer.OrdinalIgnoreCase),
            AllSourcesFailed = batches.Length > 0 && batches.All(result => result.Batch.FailedSources.Count > 0),
            Playlists = results.SelectMany(batch => batch.Playlists)
                .DistinctBy(item => (item.ProviderId, item.Playlist.Id)).ToArray()
        };
    }

    private static bool ContainsNewResults(OnlineSearchResult page, OnlineSearchResult previous) =>
        page.Tracks.ExceptBy(previous.Tracks.Select(t => t.Id), t => t.Id).Any() ||
        page.Albums.ExceptBy(previous.Albums.Select(a => a.Id), a => a.Id).Any() ||
        page.Artists.ExceptBy(previous.Artists.Select(a => a.Id), a => a.Id).Any() ||
        page.Playlists.ExceptBy(previous.Playlists.Select(p => (p.ProviderId, p.Playlist.Id)),
            p => (p.ProviderId, p.Playlist.Id)).Any();

    /// <summary>Searches every provider within the source capabilities of the loaded playback providers.</summary>
    public async Task<IReadOnlyList<SearchResult>> SearchForPlaybackAsync(
        string keyword,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sources = playbackSources.Sources.ToArray();
        if (sources.Length == 0) return [];
        var namespaces = sources.SelectMany(source =>
                source.AcceptedIdSchemes.Select(scheme => scheme.Namespace).Append(source.ProviderId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool Supported(Track track)
        {
            return sources.Any(source =>
                source.PlaybackProvider.PrimaryIdScheme.Accepts(MusicCacheIdentity.FromTrackId(track.Id)) ||
                track.ExternalIds.Any(source.PlaybackProvider.PrimaryIdScheme.Accepts));
        }

        var results = await SearchProvidersAsync(keyword, registry.Providers, provider =>
            GetNamespaces(provider).Where(namespaces.Contains).Order(StringComparer.OrdinalIgnoreCase), cancellationToken);
        return results.GroupBy(result => result.ProviderId, StringComparer.OrdinalIgnoreCase)
            .Select(group => new SearchResult(group.Key, group.SelectMany(result => result.Tracks)
                .Where(Supported).DistinctBy(track => track.Id).ToArray())).ToArray();
    }

    public Task<IReadOnlyList<SearchResult>> SearchAsync(
        string keyword,
        string? providerId,
        string? sourceNamespace,
        CancellationToken cancellationToken = default)
    {
        sourceNamespace = string.IsNullOrWhiteSpace(sourceNamespace)
            ? null
            : sourceNamespace.Trim();
        var providers = providerId is null
            ? registry.Providers
            : registry.Get(providerId) is { } selectedProvider
                ? [selectedProvider]
                : throw new ProviderException($"Provider '{providerId}' was not found.");
        return SearchProvidersAsync(keyword, providers,
            provider => sourceNamespace is null || SupportsNamespace(provider, sourceNamespace) ? [sourceNamespace] : [],
            cancellationToken);
    }

    private async Task<IReadOnlyList<SearchResult>> SearchProvidersAsync(string keyword,
        IEnumerable<IMusicProvider> providers, Func<IMusicProvider, IEnumerable<string?>> scopes, CancellationToken token)
    {
        var results = new List<SearchResult>();
        ProviderException? failure = null;
        foreach (var provider in providers)
        {
            if (provider is not ISearchProvider search) continue;
            token.ThrowIfCancellationRequested();
            var batches = await Task.WhenAll(scopes(provider).Select(async scope =>
            {
                try
                {
                    var request = new SearchRequest(keyword, SourceNamespace: scope);
                    return await SearchTracksAsync(search, request, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(error, "Search failed for {Provider}/{Namespace}", provider.Id, scope);
                    return null;
                }
            }));
            results.AddRange(batches.OfType<SearchResult>());
            if (batches.Length > 0 && batches.All(batch => batch is null))
                failure ??= new ProviderException($"Search failed for provider '{provider.Id}'.");
        }
        token.ThrowIfCancellationRequested();
        if (results.Count == 0 && failure is not null) throw failure;
        return results;
    }

    private static async Task<SearchResult> SearchTracksAsync(ISearchProvider provider, SearchRequest request,
        CancellationToken cancellationToken)
    {
        var result = await provider.SearchAsync(request, cancellationToken);
        return request.SourceNamespace is null ? result : result with
        {
            Tracks = result.Tracks.Where(track =>
                string.Equals(track.Id.ProviderId, request.SourceNamespace, StringComparison.OrdinalIgnoreCase) ||
                track.ExternalIds.Any(id => string.Equals(id.Namespace, request.SourceNamespace,
                    StringComparison.OrdinalIgnoreCase))).ToArray()
        };
    }

    private bool SupportsNamespace(IMusicProvider provider, string sourceNamespace) =>
        GetNamespaces(provider).Contains(sourceNamespace, StringComparer.OrdinalIgnoreCase);
}
