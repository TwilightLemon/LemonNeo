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

public sealed partial class CatalogDetailViewModel : TrackListViewModel, IPagedList
{
    private readonly ArtistResolver _artistResolver;
    private RemotePlaylist? _collection;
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
        _artistResolver = _host.Get<ArtistResolver>();
        Providers = _host.Get<IProviderRegistry>();
        _name = item.Name;
        _artworkUri = IsArtist ? item.ArtworkUri : null;
        ArtworkLoader = _host.Get<ArtworkService>();
        ImportCommand = new AsyncRelayCommand(ImportAsync);
        ReloadCommand = new AsyncRelayCommand(LoadAsync);
    }

    private IProviderRegistry Providers { get; }
    public CatalogItem Item { get; }
    public ArtworkService ArtworkLoader { get; }
    public bool IsArtist => Item.Kind == SearchKind.Artist;
    public bool CanImport => CanInteract && (IsArtist ? HasTracks : _collection is { Tracks.Count: > 0 });
    public bool CanReload => CanInteract && !_loaded;
    public override string PageTitle => IsArtistList
        ? $"{Name} · {_text[IsAlbumList ? LanguageManager.Keys.SearchAlbums : LanguageManager.Keys.SearchTracks]}" : Name;
    public override string? PageSummary => !_loaded ? null : IsArtist ? ArtistSummary : TrackSummary;
    public AsyncRelayCommand ImportCommand { get; }
    public AsyncRelayCommand ReloadCommand { get; }

    public override async Task ActivateAsync()
    {
        await base.ActivateAsync();
        if (!_loaded) await LoadAsync();
    }

    protected override IEnumerable<TrackRow> GetTracks() =>
        _collection?.Tracks.Take(IsAlbumList ? 0 : IsArtist && !IsArtistList ? 5 : int.MaxValue)
            .Select((track, index) => new TrackRow(track, index + 1, _text)) ?? [];

    protected override string RowKey(TrackRow row) => $"{row.Number}:{row.Identity}";

    // A filtered artist list is the exact set offered by both header actions.
    private RemotePlaylist? VisibleCollection => IsArtist && _collection is { } artist
        ? artist with { Tracks = Tracks.Select(row => row.Track).ToArray() } : _collection;

    public override Task PlayAsync(TrackRow? selected = null)
    {
        if (VisibleCollection is not { Tracks.Count: > 0 } collection) return Task.CompletedTask;
        var index = selected is null ? 0 : IsArtist ? Tracks.IndexOf(selected) : selected.Number - 1;
        if (index < 0) return Task.CompletedTask;
        return Playback.ExecutePlaybackAsync(ct =>
            _host.Get<PlaybackSessionService>().PlayPlaylistAsync(collection.Tracks, index, cancellationToken: ct));
    }

    private Task LoadAsync() => ExecuteAsync(async ct =>
    {
        var id = Item.Id ?? await ResolveItemIdAsync(ct);
        var source = Providers.Get(id.ProviderId);
        if (Item.Kind == SearchKind.Playlist && source is IPlaylistProvider playlists)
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
        else if (IsArtist && source is ICatalogProvider artists)
            await LoadArtistAsync(id, artists, ct);
        else throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);
        _loaded = true;
        RefreshTracks();
    });

    private async Task<MusicItemId> ResolveItemIdAsync(CancellationToken ct)
    {
        if (IsArtist)
            return await _artistResolver.ResolveArtistIdAsync(Item.Name, Item.SourceTrackIds, ct)
                   ?? throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable]);

        ProviderException? lookupError = null;
        foreach (var candidate in Item.SourceTrackIds)
        {
            Track? track;
            try
            {
                track = await TrackLookup.GetTrackAsync(candidate.ProviderId, candidate.RemoteId, ct);
            }
            catch (ProviderException exception)
            {
                lookupError ??= exception;
                continue;
            }

            if (Item.Kind == SearchKind.Album && track?.Album is { Id: { } id } album && MatchesName(album.Title) &&
                Providers.Get(id.ProviderId) is ICatalogProvider) return id;
        }

        throw new ProviderException(_text[LanguageManager.Keys.CatalogItemUnavailable], lookupError);
    }

    private bool MatchesName(string name) => name.Trim().Equals(Item.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    private Task ImportAsync() => ExecuteAsync(async ct =>
    {
        if (VisibleCollection is not { Tracks.Count: > 0 } collection) return;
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
        if (IsArtist) RaiseArtistProperties();
    }
}
