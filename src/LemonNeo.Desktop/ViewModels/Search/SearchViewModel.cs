using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Search;

public sealed partial class SearchViewModel : TrackListViewModel, IPagedList
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSearch))]
    private string _searchQuery = "";

    private IReadOnlyList<Track> _searchTracks = [];
    private OnlineSearchResult? _results;
    public System.Collections.ObjectModel.ObservableCollection<CatalogItem> CatalogResults { get; } = [];
    [ObservableProperty] private SearchKindOption? _selectedKind;
    [ObservableProperty] private SearchSourceOption? _selectedSource;
    [ObservableProperty] private IReadOnlyList<SearchKindOption> _kinds = [];
    [ObservableProperty] private IReadOnlyList<SearchSourceOption> _sources = [];
    private bool _restoring;
    private string? _submittedQuery;
    private int _resultsVersion;
    internal override object ScrollScope => _resultsVersion;

    public SearchViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback) : base(
        context, navigation, playback, DesktopRoutes.Search)
    {
        SearchCommand = new AsyncRelayCommand(SearchAsync);
        OpenResultCommand = new AsyncRelayCommand<CatalogItem>(item =>
            item is null ? Task.CompletedTask : Navigation.OpenCatalogItemAsync(item));
        RefreshOptions();
    }

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand<CatalogItem> OpenResultCommand { get; }
    public bool CanSearch => CanInteract && !string.IsNullOrWhiteSpace(SearchQuery);
    public bool IsTrackSearch => SelectedKind is null or { Kind: SearchKind.Track };
    public bool IsCatalogSearch => !IsTrackSearch;
    public bool HasResults => IsTrackSearch ? HasTracks : CatalogResults.Count > 0;
    public override string? PageSummary => IsTrackSearch ? base.PageSummary : null;

    public override async Task ActivateAsync()
    {
        RefreshOptions();
        await base.ActivateAsync();
    }

    partial void OnSelectedKindChanged(SearchKindOption? oldValue, SearchKindOption? newValue)
    {
        if (_restoring || newValue is null || oldValue?.Kind == newValue.Kind) return;
        RefreshOptions();
        OnPropertyChanged(nameof(IsTrackSearch));
        OnPropertyChanged(nameof(IsCatalogSearch));
        RefreshSearch();
    }

    partial void OnSelectedSourceChanged(SearchSourceOption? oldValue, SearchSourceOption? newValue)
    {
        if (_restoring || newValue is null || oldValue?.Scope == newValue.Scope) return;
        var kind = SelectedKind?.Kind ?? SearchKind.Track;
        Context.Settings.Apply<SearchPreferences>(value => kind switch
        {
            SearchKind.Album => value with { Albums = newValue.Scope },
            SearchKind.Artist => value with { Artists = newValue.Scope },
            SearchKind.Playlist => value with { Playlists = newValue.Scope },
            _ => value with { Tracks = newValue.Scope }
        });
        RefreshSearch();
    }

    protected override IEnumerable<TrackRow> GetTracks()
    {
        return _searchTracks.Select((t, index) => new TrackRow(t, index + 1, _text));
    }

    public override Task PlayAsync(TrackRow? selected = null)
    {
        return (selected ?? SelectedTrack ?? Tracks.FirstOrDefault()) is { } result
            ? Playback.ExecutePlaybackAsync(ct =>
                _host.Get<PlaybackSessionService>().PlayTrackAsync(result.Track, cancellationToken: ct))
            : Task.CompletedTask;
    }

    public Task SearchAsync() => SearchPageAsync(false);
    public bool CanLoadMore => CanInteract && _results?.NextPages.Count > 0 && SearchQuery.Trim() == _submittedQuery;
    public Task LoadMoreAsync() => CanLoadMore ? SearchPageAsync(true) : Task.CompletedTask;

    private Task SearchPageAsync(bool append)
    {
        return RunOperationAsync(async ct =>
        {
            if (string.IsNullOrWhiteSpace(SearchQuery)) throw new ArgumentException(_text[LanguageManager.Keys.SearchQueryRequired]);
            var kind = SelectedKind?.Kind ?? SearchKind.Track;
            var scope = SelectedSource?.Scope ?? new SearchScope();
            var query = SearchQuery.Trim();
            var version = _resultsVersion;
            var results = await _host.Get<SearchService>()
                .SearchOnlineAsync(query, kind, scope.ProviderId, scope.Namespace, ct, append ? _results : null);
            ct.ThrowIfCancellationRequested();
            if (version != _resultsVersion) return;
            _results = results;
            _submittedQuery = query;
            if (!append)
            {
                _resultsVersion++;
                IsSelectionMode = false;
                Filter = "";
            }
            _searchTracks = results.Tracks;
            UpdateCatalogResults(results, append);
            RefreshTracks();
            if (results.FailedSources.Count > 0)
                Notify(results.AllSourcesFailed ? NotificationLevel.Error : NotificationLevel.Warning,
                    LanguageManager.Keys.SearchSourcesFailed, string.Join(", ", results.FailedSources));
        }, busyDelay: append ? TimeSpan.FromMilliseconds(300) : TimeSpan.Zero);
    }

    private void UpdateCatalogResults(OnlineSearchResult results, bool append)
    {
        if (!append) CatalogResults.Clear();
        var artwork = _host.Get<ArtworkService>();
        var registry = _host.Get<IProviderRegistry>();
        var items = results.Albums.Select(album => new CatalogItem(SearchKind.Album, album.Id, album.Title,
                album.ArtworkUri, string.Join(" · ", album.Artists.Select(a => a.Name)
                    .Append(registry.Get(album.Id.ProviderId)?.Descriptor.Name).OfType<string>()), artwork))
            .Concat(results.Artists.Select(artist => new CatalogItem(SearchKind.Artist, artist.Id, artist.Name,
                artist.ArtworkUri, registry.Get(artist.Id.ProviderId)?.Descriptor.Name, artwork)))
            .Concat(results.Playlists.Select(result => new CatalogItem(SearchKind.Playlist,
                new MusicItemId(result.ProviderId, result.Playlist.Id), result.Playlist.Name, result.Playlist.ArtworkUri,
                string.Join(" · ", new[] { registry.Get(result.ProviderId)?.Descriptor.Name,
                    result.Playlist.TrackCount is { } count ? _text.Format(LanguageManager.Keys.RemoteTrackCount, count) : null }
                    .OfType<string>()), artwork)));
        foreach (var item in items.Skip(CatalogResults.Count)) CatalogResults.Add(item);
    }

    private void RefreshOptions()
    {
        var kind = SelectedKind?.Kind ?? SearchKind.Track;
        var preferences = Context.Settings.Get<SearchPreferences>();
        var scope = kind switch
        {
            SearchKind.Album => preferences.Albums,
            SearchKind.Artist => preferences.Artists,
            SearchKind.Playlist => preferences.Playlists,
            _ => preferences.Tracks
        } ?? new SearchScope();
        var registry = _host.Get<IProviderRegistry>();
        var providers = registry.Providers;
        var sources = new List<SearchSourceOption> { new(new SearchScope(), _text[LanguageManager.Keys.AllSearchSources]) };
        foreach (var provider in providers.Where(provider => SearchService.Supports(provider, kind))
                 .OrderBy(provider => provider.Descriptor.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            sources.Add(new SearchSourceOption(new SearchScope(provider.Id), provider.Descriptor.Name,
                registry.GetPlatform(provider.Id)?.Icon));
            if (_host.Get<SearchService>().GetNamespaces(provider) is { Count: > 1 } scopes)
                sources.AddRange(scopes.Order(StringComparer.OrdinalIgnoreCase)
                    .Select(ns => new SearchSourceOption(new SearchScope(provider.Id, ns),
                        $"{provider.Descriptor.Name} / {SourceNameResolver.Resolve(ns, registry)}", registry.GetPlatform(ns)?.Icon)));
        }
        _restoring = true;
        try
        {
            var kinds = new List<SearchKindOption>
            {
                new(SearchKind.Track, _text[LanguageManager.Keys.SearchTracks]),
                new(SearchKind.Album, _text[LanguageManager.Keys.SearchAlbums]),
                new(SearchKind.Artist, _text[LanguageManager.Keys.SearchArtists])
            };
            if (providers.Any(provider => provider is IPlaylistSearchProvider))
                kinds.Add(new(SearchKind.Playlist, _text[LanguageManager.Keys.SearchPlaylists]));
            Kinds = kinds;
            SelectedKind = Kinds.FirstOrDefault(option => option.Kind == kind) ?? Kinds[0];
            Sources = sources;
            SelectedSource = sources.FirstOrDefault(source => source.Scope == scope) ?? sources[0];
        }
        finally
        {
            _restoring = false;
        }
    }

    private void RefreshSearch()
    {
        _resultsVersion++;
        _searchTracks = [];
        _results = null;
        CatalogResults.Clear();
        IsSelectionMode = false;
        RefreshTracks();
        if (CanSearch && SearchQuery.Trim() == _submittedQuery) SearchCommand.Execute(null);
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(HasResults));
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        RefreshOptions();
        if (_results is not null) UpdateCatalogResults(_results, append: false);
    }
}

public sealed record SearchKindOption(SearchKind Kind, string Name);
public sealed record SearchSourceOption(SearchScope Scope, string Name, string? Icon = null);
