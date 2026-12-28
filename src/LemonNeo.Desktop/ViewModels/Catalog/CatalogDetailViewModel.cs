using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Catalog;

public sealed partial class CatalogDetailViewModel : TrackListViewModel
{
    private RemotePlaylist? _collection;
    private int _artistPage;
    [ObservableProperty] private bool _hasMoreTracks;
    private bool _loaded;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private string _name;
    [ObservableProperty] private Uri? _artworkUri;

    public CatalogDetailViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        CatalogItem item) : base(context, navigation, playback,
        item.Kind switch
        {
            SearchKind.Playlist => DesktopRoutes.Playlist,
            SearchKind.Album => DesktopRoutes.Album,
            _ => DesktopRoutes.Artist
        })
    {
        Item = item;
        _name = item.Name;
        _artworkUri = IsArtist ? item.ArtworkUri : null;
        ArtworkLoader = _host.Get<ArtworkService>();
        ImportCommand = new AsyncRelayCommand(ImportAsync);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync);
        ReloadCommand = new AsyncRelayCommand(LoadAsync);
    }

    public CatalogItem Item { get; }
    public ArtworkService ArtworkLoader { get; }
    public bool IsArtist => Item.Kind == SearchKind.Artist;
    public bool ShowEmptyArtist => IsArtist && _loaded && !HasTracks;
    public string EmptyArtistText => _text[UnfilteredTracks.Count == 0
        ? LanguageManager.Keys.NoArtistTracks : LanguageManager.Keys.NoResults];
    public bool CanImport => CanInteract && _collection is { Tracks.Count: > 0 };
    public bool CanReload => CanInteract && !_loaded;
    public override string PageTitle => Name;
    public override string? PageSummary => _loaded ? TrackSummary : null;
    public AsyncRelayCommand ImportCommand { get; }
    public AsyncRelayCommand LoadMoreCommand { get; }
    public AsyncRelayCommand ReloadCommand { get; }

    public override async Task ActivateAsync()
    {
        await base.ActivateAsync();
        if (!_loaded) await LoadAsync();
    }

    protected override IEnumerable<TrackRow> GetTracks() =>
        _collection?.Tracks.Select((track, index) => new TrackRow(track, index + 1, _text)) ?? [];

    protected override string RowKey(TrackRow row) => $"{row.Number}:{row.Identity}";

    public override Task PlayAsync(TrackRow? selected = null)
    {
        if (_collection is not { Tracks.Count: > 0 } collection) return Task.CompletedTask;
        var index = selected is null ? 0 : selected.Number - 1;
        return Playback.ExecutePlaybackAsync(ct =>
            _host.Get<PlaybackSessionService>().PlayPlaylistAsync(collection.Tracks, index, cancellationToken: ct));
    }

    private Task LoadAsync() => ExecuteAsync(async ct =>
    {
        var id = Item.Id ?? await ResolveItemIdAsync(ct);
        var source = _host.Get<IProviderRegistry>().Get(id.ProviderId);
        if (Item.Kind == SearchKind.Playlist && source is IPlaylistSearchProvider playlists)
        {
            _collection = await playlists.GetPlaylistAsync(id.RemoteId, ct)
                          ?? throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);
            Name = _collection.Name;
        }
        else if (Item.Kind == SearchKind.Album && source is ICatalogProvider albums)
        {
            var album = await albums.GetAlbumAsync(id.RemoteId, ct)
                     ?? throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);
            _collection = new RemotePlaylist
            {
                Id = id.RemoteId, ProviderId = id.ProviderId, Name = album.Album.Title, Description = album.Description,
                ArtworkUri = album.Album.ArtworkUri ?? Item.ArtworkUri, Tracks = album.Tracks
            };
            Name = album.Album.Title;
        }
        else if (Item.Kind == SearchKind.Artist && source is ICatalogProvider artists &&
                 await artists.GetArtistAsync(id.RemoteId, ct) is { } artist)
        {
            Name = artist.Name;
            ArtworkUri = artist.ArtworkUri ?? Item.ArtworkUri;
            var page = source is IArtistTrackProvider catalogue
                ? await catalogue.GetArtistTracksAsync(id.RemoteId, 1, ct)
                : await SearchArtistTracksAsync(source, artist, ct);
            ct.ThrowIfCancellationRequested();
            _collection = new RemotePlaylist
            {
                Id = id.RemoteId, ProviderId = id.ProviderId, Name = artist.Name, ArtworkUri = ArtworkUri,
                Tracks = page.Tracks.DistinctBy(track => track.Id).ToArray()
            };
            _artistPage = 1;
            HasMoreTracks = page.HasMore && _collection.Tracks.Count > 0;
        }
        else throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);
        _loaded = true;
        RefreshTracks();
    });

    private static async Task<ArtistTrackPage> SearchArtistTracksAsync(IMusicProvider? source, Artist artist,
        CancellationToken ct)
    {
        if (source is not ISearchProvider search) return new([], false);
        var result = await search.SearchAsync(new SearchRequest(artist.Name), ct);
        // Other providers may only support keyword search. Never merge namesakes.
        return new(result.Tracks.Where(track => track.Artists.Any(credit => credit.Id == artist.Id)).ToArray(), false);
    }

    private Task LoadMoreAsync() => ExecuteAsync(async ct =>
    {
        if (!HasMoreTracks || _collection is not { } current ||
            _host.Get<IProviderRegistry>().Get(current.ProviderId) is not IArtistTrackProvider catalogue) return;
        var next = await catalogue.GetArtistTracksAsync(current.Id, _artistPage + 1, ct);
        ct.ThrowIfCancellationRequested();
        var tracks = current.Tracks.Concat(next.Tracks).DistinctBy(track => track.Id).ToArray();
        HasMoreTracks = next.HasMore && tracks.Length > current.Tracks.Count;
        _artistPage++;
        _collection = current with { Tracks = tracks };
        RefreshTracks();
    });

    private async Task<MusicItemId> ResolveItemIdAsync(CancellationToken ct)
    {
        var lookup = _host.Get<TrackLookupService>();
        var registry = _host.Get<IProviderRegistry>();
        ProviderException? lookupError = null;
        foreach (var candidate in Item.SourceTrackIds)
        {
            Track? track;
            try
            {
                track = await lookup.GetTrackAsync(candidate.ProviderId, candidate.RemoteId, ct);
            }
            catch (ProviderException exception)
            {
                lookupError ??= exception;
                continue;
            }

            var resolved = Item.Kind == SearchKind.Album
                ? track?.Album is { } album && MatchesName(album.Title) ? album.Id : null
                : track?.Artists.FirstOrDefault(artist => MatchesName(artist.Name))?.Id;
            if (resolved is { } id && registry.Get(id.ProviderId) is ICatalogProvider) return id;
        }

        throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable], lookupError);
    }

    private bool MatchesName(string name) => name.Trim().Equals(Item.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    private Task ImportAsync() => ExecuteAsync(async ct =>
    {
        if (_collection is not { } collection) return;
        ct.ThrowIfCancellationRequested();
        var library = _host.Get<LibraryService>();
        var local = _host.Get<ImportService>().ImportRemote(collection);
        try
        {
            await library.SaveAsync(ct);
        }
        catch
        {
            _host.Get<PlaylistService>().Delete(local.Id);
            throw;
        }
        Context.RefreshLibrary();
        Notify(NotificationLevel.Success, LanguageManager.Keys.RemoteImported, local.Name, local.Items.Count);
    });

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanReload));
        OnPropertyChanged(nameof(ShowEmptyArtist));
        OnPropertyChanged(nameof(EmptyArtistText));
    }
}
