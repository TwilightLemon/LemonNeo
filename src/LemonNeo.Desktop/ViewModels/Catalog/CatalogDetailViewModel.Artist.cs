using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Discovery;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Catalog;

public sealed partial class CatalogDetailViewModel
{
    private int _artistPage;
    private int _albumPage;
    private ArtistAlbumPage _albums = new([], false);
    private IReadOnlyList<Track> _popularTracks = [];
    public bool IsArtistList { get; private init; }
    public bool IsAlbumList { get; private init; }
    [ObservableProperty] private string? _biography;
    [ObservableProperty] private bool _canSortArtist;
    [ObservableProperty] private bool _latestTracks;
    [ObservableProperty] private bool _latestAlbums;
    [ObservableProperty] private bool _albumsFailed;
    [ObservableProperty] private bool _songsFailed;
    private readonly Dictionary<MusicItemId, DiscoveryCard> _albumCardCache = [];
    private readonly TrackCollection<DiscoveryCard> _albumCards = [];
    public IReadOnlyList<DiscoveryCard> AlbumCards => _albumCards;
    public bool HasAlbumCards => AlbumCards.Count > 0;
    public bool ShowEmptyAlbums => _loaded && !AlbumsFailed && !HasAlbumCards;
    public bool CanLoadMore => IsArtistList && CanInteract && (IsAlbumList ? _albums.HasMore : HasMoreTracks);
    public bool ShowSongs => !IsAlbumList;
    internal override object? ScrollScope => IsArtistList ? (IsAlbumList ? LatestAlbums : LatestTracks) : null;
    private string? _artistSource;
    private bool _noTrackProvider;
    [ObservableProperty] private bool _hasMoreTracks;
    [ObservableProperty] private int? _artistTotal;
    [ObservableProperty] private IReadOnlyList<CatalogItem> _otherArtists = [];
    [ObservableProperty] private string? _otherArtistsStatus;

    public string ArtistPlatform => Providers.Get(_artistSource ?? Item.Id?.ProviderId ?? "")?.Descriptor.Name
        ?? Item.Subtitle ?? "";
    public bool CanFindOtherArtists => _artistSource is not null && OtherSources.Any();
    private IEnumerable<IMusicProvider> OtherSources => Providers.Providers.Where(provider =>
        provider is ICatalogProvider && !provider.Id.Equals(_artistSource, StringComparison.OrdinalIgnoreCase));
    public bool ShowEmptyArtist => IsArtist && !IsAlbumList && _loaded && !SongsFailed && !HasTracks;
    public string EmptyArtistText => _text[UnfilteredTracks.Count > 0 ? LanguageManager.Keys.NoResults
        : _noTrackProvider ? LanguageManager.Keys.ArtistTracksUnsupported : LanguageManager.Keys.NoArtistTracks];
    public string ArtistPlayLabel => _text.Format(LanguageManager.Keys.PlayArtistTracks, Tracks.Count);
    public string ArtistImportLabel => _text.Format(LanguageManager.Keys.ImportArtistTracks, Tracks.Count);

    private string? ArtistSummary
    {
        get
        {
            if (IsAlbumList)
                return _albums.TotalCount is { } albumCount
                    ? _text.Format(LanguageManager.Keys.ArtistCatalogAlbums, albumCount) : null;
            if (IsArtistList)
                return ArtistTotal is { } trackCount
                    ? _text.Format(LanguageManager.Keys.ArtistCatalogTracks, trackCount) : null;

            var parts = new List<string>();
            if (ArtistTotal is { } tracks) parts.Add(_text.Format(LanguageManager.Keys.RemoteTrackCount, tracks));
            if (_albums.TotalCount is { } albums) parts.Add(_text.Format(LanguageManager.Keys.ArtistAlbumCount, albums));
            return string.Join(" · ", parts);
        }
    }

    private async Task LoadArtistAsync(MusicItemId id, ICatalogProvider source, Artist? artist, CancellationToken ct)
    {
        _artistSource = id.ProviderId;
        OnPropertyChanged(nameof(ArtistPlatform));
        OnPropertyChanged(nameof(CanFindOtherArtists));
        artist ??= await source.GetArtistAsync(id.RemoteId, ct);
        if (artist is null || artist.Id != id)
            throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);
        Name = artist.Name;
        ArtworkUri = artist.ArtworkUri ?? Item.ArtworkUri;

        Biography = string.IsNullOrWhiteSpace(artist.Biography) ? null : artist.Biography.Trim();
        CanSortArtist = source is IArtistDiscographyProvider;
        _collection = new RemotePlaylist { Id = id.RemoteId, ProviderId = id.ProviderId, Name = artist.Name,
            ArtworkUri = ArtworkUri, Tracks = [] };
        var songs = LoadFirstSongsAsync(source, ct);
        var albums = source is IArtistDiscographyProvider discography
            ? LoadFirstAlbumsAsync(discography, ct) : Task.CompletedTask;
        await Task.WhenAll(songs, albums);
        ct.ThrowIfCancellationRequested();
        RefreshAlbums();
    }

    private async Task LoadFirstSongsAsync(ICatalogProvider source, CancellationToken ct)
    {
        try
        {
            var current = _collection!;
            ArtistTrackPage page;
            if (source is IArtistDiscographyProvider discography)
                page = await discography.GetArtistTracksAsync(current.Id, 1, ArtistSort.Popular, ct);
            else if (source is IArtistTrackProvider catalogue)
                page = await catalogue.GetArtistTracksAsync(current.Id, 1, ct);
            else if (source is ISearchProvider search)
            {
                var result = await search.SearchAsync(new SearchRequest(Name), ct);
                var id = new MusicItemId(current.ProviderId, current.Id);
                page = new(result.Tracks.Where(t => t.Artists.Any(a => a.Id == id)).ToArray(), false);
            }
            else
            {
                _noTrackProvider = true;
                page = new([], false);
            }
            ct.ThrowIfCancellationRequested();
            SetSongs(page, 1, false);
            SongsFailed = false;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { SongsFailed = true; }
    }

    private async Task LoadFirstAlbumsAsync(IArtistDiscographyProvider source, CancellationToken ct)
    {
        try
        {
            var page = await source.GetArtistAlbumsAsync(_collection!.Id, 1, ArtistSort.Popular, ct);
            ct.ThrowIfCancellationRequested();
            SetAlbums(page, 1, false);
            AlbumsFailed = false;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { AlbumsFailed = true; }
    }

    private void SetSongs(ArtistTrackPage page, int number, bool latest)
    {
        var current = _collection!;
        var rows = number == 1 ? page.Tracks : current.Tracks.Concat(page.Tracks);
        var tracks = rows.DistinctBy(track => track.Id).ToArray();
        _collection = current with { Tracks = tracks };
        if (!latest && number == 1) _popularTracks = tracks;
        _artistPage = number;
        ArtistTotal = page.TotalCount ?? ArtistTotal;
        HasMoreTracks = page.HasMore;
        LatestTracks = latest;
    }

    private void SetAlbums(ArtistAlbumPage page, int number, bool latest)
    {
        if (number == 1) _albumCardCache.Clear();
        var rows = number == 1 ? page.Albums : _albums.Albums.Concat(page.Albums);
        _albums = page with { Albums = rows.DistinctBy(a => a.Id).ToArray(), TotalCount = page.TotalCount ?? _albums.TotalCount };
        _albumPage = number;
        LatestAlbums = latest;
    }

    private void RefreshAlbums()
    {
        var arranged = _artistSource is { } id && Providers.Get(id) is IArtistDiscographyProvider provider
            ? provider.ArrangeAlbums(_albums, LatestAlbums ? ArtistSort.Latest : ArtistSort.Popular, _popularTracks)
            : _albums;
        IEnumerable<Album> albums = arranged.Albums;
        if (!IsArtistList) albums = albums.Take(4);
        var cards = new List<DiscoveryCard>();
        foreach (var album in albums)
        {
            if (!_albumCardCache.TryGetValue(album.Id, out var card))
            {
                var item = new CatalogItem(SearchKind.Album, album.Id, album.Title, album.ArtworkUri);
                card = new DiscoveryCard(album.Title,
                    album.ReleaseDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    album.ArtworkUri, ArtworkLoader, new AsyncRelayCommand(() => Navigation.OpenCatalogItemAsync(item)));
                _albumCardCache[album.Id] = card;
            }
            cards.Add(card);
        }
        _albumCards.Update(cards, replaceResults: false);
        OnPropertyChanged(nameof(HasAlbumCards));
        OnPropertyChanged(nameof(PageSummary));
    }

    internal CatalogDetailViewModel CreateArtistList(bool albums)
    {
        // Reuse the immutable first pages without changing the overview when the list is sorted or extended.
        var list = new CatalogDetailViewModel(Context, Navigation, Playback, Item)
        {
            IsArtistList = true, IsAlbumList = albums, _artistSource = _artistSource,
            _loaded = true, _collection = _collection, _artistPage = _artistPage, _albumPage = _albumPage,
            _albums = _albums, _popularTracks = _popularTracks,
            Name = Name, ArtworkUri = ArtworkUri, ArtistTotal = ArtistTotal, HasMoreTracks = HasMoreTracks,
            LatestTracks = LatestTracks, LatestAlbums = LatestAlbums, CanSortArtist = CanSortArtist
        };
        list.RefreshTracks();
        if (albums) list.RefreshAlbums();
        return list;
    }

    [RelayCommand]
    private Task ShowAllSongsAsync() => Navigation.OpenArtistListAsync(this, false);
    [RelayCommand]
    private Task ShowAllAlbumsAsync() => Navigation.OpenArtistListAsync(this, true);

    [RelayCommand]
    private Task SortSongsAsync(string order) => ChangePageAsync(false, order == "latest", 1);
    [RelayCommand]
    private Task SortAlbumsAsync(string order) => ChangePageAsync(true, order == "latest", 1);

    public Task LoadMoreAsync() => CanLoadMore ? ChangePageAsync(IsAlbumList, IsAlbumList ? LatestAlbums : LatestTracks,
        (IsAlbumList ? _albumPage : _artistPage) + 1) : Task.CompletedTask;

    private Task ChangePageAsync(bool albums, bool latest, int page)
    {
        if (_collection is not { } current || Providers.Get(current.ProviderId) is not ICatalogProvider source)
            return Task.CompletedTask;
        if (page == 1 && (albums ? !AlbumsFailed && latest == LatestAlbums : !SongsFailed && latest == LatestTracks))
            return Task.CompletedTask;
        return RunOperationAsync(async ct =>
        {
            var sort = latest ? ArtistSort.Latest : ArtistSort.Popular;
            if (albums && source is IArtistDiscographyProvider releases)
            {
                var next = await releases.GetArtistAlbumsAsync(current.Id, page, sort, ct);
                ct.ThrowIfCancellationRequested();
                SetAlbums(next, page, latest);
                AlbumsFailed = false;
                RefreshAlbums();
            }
            else if (!albums)
            {
                if (source is IArtistTrackProvider songs)
                {
                    var next = songs is IArtistDiscographyProvider discography
                        ? await discography.GetArtistTracksAsync(current.Id, page, sort, ct)
                        : await songs.GetArtistTracksAsync(current.Id, page, ct);
                    ct.ThrowIfCancellationRequested();
                    SetSongs(next, page, latest);
                    SongsFailed = false;
                }
                else await LoadFirstSongsAsync(source, ct);
                if (page == 1)
                {
                    IsSelectionMode = false;
                    SelectedTrack = null;
                    Filter = "";
                    RefreshProjection();
                    if (!IsArtistList) RefreshAlbums();
                }
                else RefreshTracks();
            }
        }, busyDelay: TimeSpan.FromMilliseconds(250));
    }

    [RelayCommand]
    private Task OpenOtherArtistAsync(CatalogItem item) => CanInteract && OtherArtists.Contains(item)
        ? Navigation.OpenCatalogItemAsync(item) : Task.CompletedTask;

    internal async Task FindOtherArtistsAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, LifetimeToken);
        var ct = linked.Token;
        OtherArtists = [];
        OtherArtistsStatus = _text[LanguageManager.Keys.Working];
        var query = new SearchRequest(Name, Limit: 5);
        var batches = OtherSources.Select(async provider =>
        {
            try
            {
                var matches = await ((ICatalogProvider)provider).SearchArtistsAsync(query, ct);
                var items = matches.Where(artist => artist.Id.ProviderId == provider.Id)
                    .DistinctBy(artist => artist.Id).Take(query.Limit)
                    .Select(artist => new CatalogItem(SearchKind.Artist, artist.Id, artist.Name, artist.ArtworkUri,
                        provider.Descriptor.Name, ArtworkLoader)).ToArray();
                return (Items: items, Failed: (string?)null);
            }
            catch (Exception)
            {
                return (Items: Array.Empty<CatalogItem>(), Failed: (string?)provider.Descriptor.Name);
            }
        }).ToArray();
        var failed = new List<string>();
        // Show each platform as soon as it responds. Never auto-select a namesake.
        await foreach (var completed in Task.WhenEach(batches).WithCancellation(ct))
        {
            var batch = await completed;
            ct.ThrowIfCancellationRequested();
            if (batch.Failed is { } name) failed.Add(name);
            else OtherArtists = OtherArtists.Concat(batch.Items)
                .OrderByDescending(item => item.Name.Trim().Equals(query.Keyword.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        OtherArtistsStatus = failed.Count > 0
            ? _text.Format(LanguageManager.Keys.SearchSourcesFailed, string.Join(", ", failed))
            : OtherArtists.Count == 0 ? _text[LanguageManager.Keys.OnlineSearchNoResults] : null;
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        if (!IsArtist) return;
        RaiseArtistProperties();
        if (OtherArtists.Count > 0)
            OtherArtists = OtherArtists.Select(item => item.Id is { } id
                ? item with { Subtitle = Providers.Get(id.ProviderId)?.Descriptor.Name }
                : item).ToArray();
    }

    private void RaiseArtistProperties()
    {
        OnPropertyChanged(nameof(ShowEmptyArtist));
        OnPropertyChanged(nameof(ShowEmptyAlbums));
        OnPropertyChanged(nameof(EmptyArtistText));
        OnPropertyChanged(nameof(ArtistPlayLabel));
        OnPropertyChanged(nameof(ArtistImportLabel));
        OnPropertyChanged(nameof(ArtistPlatform));
    }
}
