using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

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

public sealed class SearchService(IProviderRegistry registry, IPlaybackSourceProviderRegistry playbackSources)
{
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
            (sourceNamespace is null || provider is ISearchProvider search && SupportsNamespace(search, sourceNamespace)));
        var batches = await Task.WhenAll(providers.Select(async provider =>
        {
            var page = previous?.NextPages[provider.Id] ?? 1;
            var request = new SearchRequest(keyword, (provider as IPagedSearchProvider)?.SearchPageSize ?? 50,
                sourceNamespace) { Page = page };
            try
            {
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

        var results = new List<SearchResult>();
        foreach (var search in registry.Providers.OfType<ISearchProvider>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var provider = (IMusicProvider)search;
            var scopes = search.SearchNamespaces.Where(namespaces.Contains).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (scopes.Length == 0) continue;
            var found = await Task.WhenAll(scopes.Select(scope =>
                SearchAsync(keyword, provider.Id, scope, cancellationToken)));
            var tracks = found.SelectMany(batch => batch).SelectMany(result => result.Tracks)
                .Where(Supported).DistinctBy(track => track.Id).ToArray();
            results.Add(new SearchResult(provider.Id, tracks));
        }

        return results;
    }

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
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
        var results = new List<SearchResult>();

        foreach (var searchProvider in providers.OfType<ISearchProvider>()
                     .Where(search => sourceNamespace is null || SupportsNamespace(search, sourceNamespace)))
            try
            {
                var result = await SearchTracksAsync(searchProvider,
                    new SearchRequest(keyword, SourceNamespace: sourceNamespace), cancellationToken);
                results.Add(result);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not ProviderException)
            {
                throw new ProviderException($"Search failed for provider '{((IMusicProvider)searchProvider).Id}'.",
                    exception);
            }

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

    private static bool SupportsNamespace(ISearchProvider search, string sourceNamespace) =>
        search.SearchNamespaces.Contains(sourceNamespace, StringComparer.OrdinalIgnoreCase);
}
