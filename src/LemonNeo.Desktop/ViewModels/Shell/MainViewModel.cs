using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Library;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.ViewModels.Metadata;
using LemonNeo.Desktop.ViewModels.Online;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Search;
using LemonNeo.Desktop.ViewModels.Settings;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Tools;

namespace LemonNeo.Desktop.ViewModels.Shell;

/// <summary>The shell presents startup state and owns navigation; the controller owns startup execution.</summary>
public sealed partial class MainViewModel : PageViewModel
{
    private bool _immersive;
    private bool _isLyricsExpanded;
    private bool _isQueueOpen;
    private PlaybackQueueViewModel? _queueDrawer;
    private SearchViewModel? _searchPage;
    private string _searchQuery = "";
    private PlaylistMenuItemViewModel? _selectedPlaylist;
    private readonly IDisposable _visualEffectsSubscription;

    public MainViewModel(DesktopHost host, LocalizationService text, AppearanceService appearance,
        ArtworkService artwork)
        : base(new DesktopContext(host, text, appearance), "Library")
    {
        Playback = new PlaybackViewModel(Context, artwork);
        Navigation = new DesktopNavigation(CreatePage, Context, Playback);
        SearchCommand = new AsyncRelayCommand(SubmitSearchAsync, () => CanSearch);
        ToggleLyricsExpandedCommand = new RelayCommand(ToggleLyricsExpanded, () => Navigation.IsLyrics);
        ToggleQueueCommand = new RelayCommand(ToggleQueue);
        CloseQueueCommand = new RelayCommand(() => IsQueueOpen = false, () => IsQueueOpen);
        _visualEffectsSubscription =
            Context.Settings.Subscribe<VisualEffectsPreferences>(_ => OnPropertyChanged(nameof(VisualEffects)));
        Navigation.PropertyChanged += OnNavigationChanged;
        Navigation.Initialize();
        Context.LibraryChanged += OnLibraryChanged;
        Playback.MetadataChanged += RefreshFavorite;
        Context.LibraryChanged += RefreshFavorite;
        Context.DiscoveryAccounts.CollectionChanged += RefreshFavorite;
    }

    public DesktopContext SharedContext => Context;
    public PlaybackViewModel Playback { get; }
    public DesktopNavigation Navigation { get; }
    private readonly TrackCollection<object> _playlistRows = [];
    public ObservableCollection<object> PlaylistRows => _playlistRows;
    private IEnumerable<PlaylistMenuItemViewModel> Playlists => _playlistRows.OfType<PlaylistMenuItemViewModel>();
    public VisualEffectsPreferences VisualEffects => Context.Settings.Get<VisualEffectsPreferences>();

    public PlaylistMenuItemViewModel? SelectedPlaylist
    {
        get => _selectedPlaylist;
        set
        {
            SetProperty(ref _selectedPlaylist, value);
            if (value is not null && (Navigation.Current is not LibraryViewModel { IsLibrary: true } library ||
                                      library.SelectedPlaylist?.Id != value.Id))
                _ = Navigation.NavigateAsync(DesktopRoutes.Library, value.Id);
        }
    }

    public Task CreatePlaylistAsync(string name, string? description = null, string? folderPath = null,
        bool synchronize = false, string? providerId = null)
    {
        var origin = Navigation.Current;
        return ExecuteAsync(async ct =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var playlists = _host.Get<PlaylistService>();
            Playlist playlist;
            FolderImportResult? import = null;
            if (folderPath is null)
            {
                playlist = providerId is null
                    ? playlists.Create(name, description)
                    : await _host.Get<PlaylistSyncService>().CreateOnlinePlaylistAsync(providerId, name,
                        description, ct);
            }
            else
            {
                var importer = _host.Get<FolderImportService>();
                var scan = await Task.Run(() => importer.ScanAsync(folderPath, cancellationToken: ct), ct);
                ct.ThrowIfCancellationRequested();
                if (synchronize)
                {
                    playlist = _host.Get<PlaylistSyncService>().ImportFolder(scan, name, description);
                    import = new FolderImportResult(playlist, scan.Tracks.Count, scan.SkippedFiles);
                }
                else
                {
                    import = importer.ImportScan(scan, name);
                    playlist = playlists.Update(import.Playlist.Id, name, description);
                }
            }

            await _host.Get<LibraryService>().SaveAsync(ct);
            Context.RefreshLibrary();
            if (ReferenceEquals(Navigation.Current, origin))
                await Navigation.NavigateAsync(DesktopRoutes.Library, playlist.Id);
            if (import is null) Notify(NotificationLevel.Success, LanguageManager.Keys.PlaylistCreated, playlist.Name);
            else Notify(import.SkippedFiles.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success,
                LanguageManager.Keys.Imported, import.ImportedTracks, import.SkippedFiles.Count);
        });
    }

    internal Playlist? FileDropPlaylist => Navigation.Current is LibraryViewModel { CanEditPlaylist: true } page
        ? page.SelectedPlaylist
        : _host.Get<PlaylistService>().DefaultImportPlaylist;

    internal Task ImportDropAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders,
        Guid? itemId, bool after,
        Func<string, Track[], Track[], Task<Track[]?>> review)
    {
        var page = Navigation.Current;
        var playlistId = FileDropPlaylist?.Id;
        return ExecuteAsync(async ct =>
        {
            var result = await _host.Get<LocalMusicImportService>().ImportAsync(files, folders,
                _text[LanguageManager.Keys.DefaultImportPlaylist], playlistId, itemId, after, ct, review);
            if (result.Destination is null && result.SkippedFiles == 0) return;
            Context.RefreshLibrary();
            if (result.Destination is { } destination && ReferenceEquals(page, Navigation.Current) &&
                !Navigation.IsNavigating && !ct.IsCancellationRequested)
                await Navigation.NavigateAsync(DesktopRoutes.Library, destination.Id);
            if (result.SkippedFiles == 0 && folders.Count == 0 && result.Destination is { } playlist)
                Notify(NotificationLevel.Success, LanguageManager.Keys.TracksAdded, result.ImportedTracks, playlist.Name);
            else
                Notify(result.SkippedFiles > 0 ? NotificationLevel.Warning : NotificationLevel.Success,
                    LanguageManager.Keys.Imported, result.ImportedTracks, result.SkippedFiles);
        });
    }

    public LibraryViewModel Queue => Navigation.GetPage<LibraryViewModel>(DesktopRoutes.Queue);
    public SearchViewModel Search => Navigation.GetPage<SearchViewModel>(DesktopRoutes.Search);
    public OnlineViewModel Online => Navigation.GetPage<OnlineViewModel>(DesktopRoutes.Online);
    public AccountsViewModel Accounts => Navigation.GetPage<AccountsViewModel>(DesktopRoutes.Accounts);
    public ToolsViewModel Tools => Navigation.GetPage<ToolsViewModel>(DesktopRoutes.Tools);
    public SettingsViewModel Settings => Navigation.GetPage<SettingsViewModel>(DesktopRoutes.Settings);
    public LyricsViewModel Lyrics => Navigation.GetPage<LyricsViewModel>(DesktopRoutes.Lyrics);

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (!SetProperty(ref _searchQuery, value)) return;
            if (_searchPage is { } search && ReferenceEquals(Navigation.Current, search)) search.SearchQuery = value;
            OnPropertyChanged(nameof(CanSearch));
            SearchCommand.NotifyCanExecuteChanged();
        }
    }

    public bool CanSearch => Context.IsInitialized && !string.IsNullOrWhiteSpace(SearchQuery) &&
                             _searchPage?.CanInteract != false;

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand ToggleLyricsExpandedCommand { get; }

    public bool ShowLyricsExpansion => Navigation.IsLyrics && !_immersive;

    internal void SetLyricImmersion(bool active, bool previouslyExpanded)
    {
        _immersive = active;
        if (active) IsQueueOpen = false;
        IsLyricsExpanded = Navigation.IsLyrics && (active || previouslyExpanded);
        OnPropertyChanged(nameof(ShowLyricsExpansion));
    }

    public bool IsLyricsExpanded
    {
        get => _isLyricsExpanded;
        private set => SetProperty(ref _isLyricsExpanded, value);
    }

    public PlaybackQueueViewModel? QueueDrawer
    {
        get => _queueDrawer;
        private set => SetProperty(ref _queueDrawer, value);
    }

    public bool IsQueueOpen
    {
        get => _isQueueOpen;
        set
        {
            if (SetProperty(ref _isQueueOpen, value)) CloseQueueCommand.NotifyCanExecuteChanged();
        }
    }

    public RelayCommand ToggleQueueCommand { get; }
    public RelayCommand CloseQueueCommand { get; }

    private void ToggleLyricsExpanded()
    {
        if (_immersive || !Navigation.IsLyrics) return;
        IsQueueOpen = false;
        IsLyricsExpanded = !IsLyricsExpanded;
    }

    private void ToggleQueue()
    {
        if (!IsQueueOpen)
        {
            QueueDrawer ??= new PlaybackQueueViewModel(Context, Playback, Navigation);
            _ = QueueDrawer.ActivateAsync();
        }

        IsQueueOpen = !IsQueueOpen;
    }

    private async Task SubmitSearchAsync()
    {
        if (!CanSearch) return;
        var query = SearchQuery.Trim();
        var page = Search;
        if (!page.CanInteract) return;
        page.SearchQuery = query;
        await Navigation.NavigateAsync(DesktopRoutes.Search);
        await page.SearchAsync();
    }

    private SearchViewModel CreateSearchPage()
    {
        _searchPage = new SearchViewModel(Context, Navigation, Playback);
        _searchPage.PropertyChanged += OnSearchChanged;
        return _searchPage;
    }

    private void OnSearchChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SearchViewModel.SearchQuery) &&
            ReferenceEquals(Navigation.Current, _searchPage))
            SearchQuery = _searchPage!.SearchQuery;
        if (args.PropertyName == nameof(CanInteract))
        {
            OnPropertyChanged(nameof(CanSearch));
            SearchCommand.NotifyCanExecuteChanged();
        }
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        OnPropertyChanged(nameof(CanToggleFavorite));
        OnPropertyChanged(nameof(CanSearch));
        SearchCommand.NotifyCanExecuteChanged();
    }

    private PageViewModel CreatePage(string route, Guid? playlist)
    {
        return route switch
        {
            DesktopRoutes.Library when playlist is null => new LibraryHomeViewModel(Context, Navigation, Playback),
            DesktopRoutes.Library or DesktopRoutes.Queue => new LibraryViewModel(Context, Navigation, Playback, route,
                playlist),
            DesktopRoutes.Search => CreateSearchPage(),
            DesktopRoutes.Online => new OnlineViewModel(Context, Navigation, Playback),
            DesktopRoutes.Accounts => new AccountsViewModel(Context),
            DesktopRoutes.Editor => new TrackEditorPageViewModel(Context, Navigation, Playback, null),
            DesktopRoutes.Tools => new ToolsViewModel(Context),
            DesktopRoutes.Settings => new SettingsViewModel(Context),
            DesktopRoutes.Lyrics => new LyricsViewModel(Context, Playback),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown desktop route.")
        };
    }

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(DesktopNavigation.Current)) return;
        if (!Navigation.IsLyrics) IsLyricsExpanded = false;
        OnPropertyChanged(nameof(ShowLyricsExpansion));
        IsQueueOpen = false;
        ToggleLyricsExpandedCommand.NotifyCanExecuteChanged();
        SyncPlaylistSelection();
        if (Navigation.Current is SearchViewModel search) SearchQuery = search.SearchQuery;
    }

    private void SyncPlaylistSelection()
    {
        var playlistId = Navigation.Current is LibraryViewModel { IsLibrary: true } library
            ? library.SelectedPlaylist?.Id
            : null;
        SetProperty(ref _selectedPlaylist, Playlists.FirstOrDefault(p => p.Id == playlistId), nameof(SelectedPlaylist));
    }

    private void OnLibraryChanged(object? sender, EventArgs args)
    {
        var preferences = Preferences;
        var mirrors = _host.Get<LibraryService>().Current.Mirrors.ToDictionary(m => m.PlaylistId);
        var providers = _host.Get<IProviderRegistry>();
        var pinned = preferences.PinnedPlaylists.ToHashSet();
        var query = PlaylistQuery.Trim();
        var entries = Context.Playlists.Select(playlist =>
        {
            var mirror = mirrors.GetValueOrDefault(playlist.Id);
            var source = mirror switch
            {
                null => _text[LanguageManager.Keys.LocalLists],
                { SourceKind: PlaylistSourceKind.Folder } => _text[LanguageManager.Keys.FolderLists],
                _ => providers.Get(mirror.ProviderId)?.Descriptor.Name ?? mirror.ProviderId
            };
            var folder = preferences.PlaylistFolders.GetValueOrDefault(playlist.Id);
            var group = pinned.Contains(playlist.Id) ? new PlaylistGroup(null, IsPinned: true) :
                preferences.Grouping switch
                {
                    PlaylistGrouping.Source => new PlaylistGroup(source, SourceId: mirror?.ProviderId),
                    PlaylistGrouping.Folder => new PlaylistGroup(folder ?? _text[LanguageManager.Keys.NoFolder]),
                    _ => new PlaylistGroup(null)
                };
            return (playlist, mirror, source, folder, group);
        }).Where(e => e.playlist.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                      e.folder?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true)
          .GroupBy(e => e.group)
          .OrderByDescending(g => g.Key.IsPinned)
          .ThenBy(g => g.Key.Heading, StringComparer.CurrentCultureIgnoreCase);

        var items = Playlists.ToDictionary(p => p.Id);
        var headings = _playlistRows.OfType<PlaylistGroup>().ToDictionary(g => g);
        var rows = new List<object>();
        foreach (var group in entries)
        {
            if (group.Key.Heading is not null)
                rows.Add(headings.GetValueOrDefault(group.Key, group.Key));
            foreach (var entry in group)
            {
                var playlist = entry.playlist;
                var artworkUri = PlaylistArtworkFiles.ResolveForDisplay(_host.StorageLocations.LibraryDirectory, playlist);
                if (items.TryGetValue(playlist.Id, out var item))
                    item.Update(playlist, artworkUri);
                else
                    item = new PlaylistMenuItemViewModel(playlist, artworkUri, _host.Get<ArtworkService>());
                item.SetGroup(group.Key, entry.mirror, entry.source);
                rows.Add(item);
            }
        }
        _playlistRows.Update(rows, replaceResults: false);
        SyncPlaylistSelection();
    }

    private string _playlistQuery = "";
    public string PlaylistQuery
    {
        get => _playlistQuery;
        set
        {
            if (SetProperty(ref _playlistQuery, value ?? "")) OnLibraryChanged(this, EventArgs.Empty);
        }
    }

    internal bool CanArrange => CanInteract && string.IsNullOrWhiteSpace(PlaylistQuery);

    internal static bool CanDropPlaylist(object source, object target) =>
        source is PlaylistMenuItemViewModel from && target is PlaylistMenuItemViewModel to &&
        from.Id != to.Id && from.Group == to.Group;

    internal Task OrganizeAsync(Func<LibraryPreferences, LibraryPreferences> update) => ExecuteAsync(async ct =>
    {
        Context.Settings.Apply(update);
        await _host.Settings.SaveAsync(ct);
        OnLibraryChanged(this, EventArgs.Empty);
    });

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        RefreshFavorite(this, EventArgs.Empty);
        if (Context.IsInitialized) OnLibraryChanged(this, EventArgs.Empty);
    }

    public Task ReorderPlaylistsAsync(PlaylistMenuItemViewModel source, PlaylistMenuItemViewModel target, bool after)
    {
        if (!CanArrange || !CanDropPlaylist(source, target) || !Playlists.Contains(source) || !Playlists.Contains(target))
            return Task.CompletedTask;
        var order = Context.Playlists.Select(p => p.Id).ToArray();
        var members = Playlists.Where(p => p.Group == source.Group).Select(p => p.Id).ToHashSet();
        var updated = LibraryPreferences.ReorderGroup(order, members, source.Id, target.Id, after);
        if (order.SequenceEqual(updated)) return Task.CompletedTask;
        return ExecuteAsync(async ct =>
        {
            Context.Settings.Apply<LibraryPreferences>(preferences => preferences with { PlaylistOrder = updated });
            await _host.Settings.SaveAsync(ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.Saved);
        });
    }

    internal void BeginStartup()
    {
        SetStatus(LanguageManager.Keys.Loading);
        IsBusy = true;
        RaiseInteractionProperties();
    }

    internal async Task CompleteStartupAsync()
    {
        Context.IsInitialized = true;
        Context.DecoderControls.Initialize();
        Context.RefreshLibrary();
        var report = _host.Plugins.LastReport;
        if (report.Failures.Count > 0)
            Notify(NotificationLevel.Warning, LanguageManager.Keys.PluginFailures, report.Failures.Count);
        Playback.UpdateSnapshot();
        await Navigation.Current.ActivateAsync();
        FinishStartup();
        Context.Updates.CheckAtStartup();
        Context.Synchronization.Start();
    }

    internal void FinishStartup()
    {
        SetStatus(null);
        IsBusy = false;
        RaiseInteractionProperties();
    }

    public override async ValueTask DisposeAsync()
    {
        await Context.Synchronization.DisposeAsync();
        Context.LibraryChanged -= OnLibraryChanged;
        Playback.MetadataChanged -= RefreshFavorite;
        Context.LibraryChanged -= RefreshFavorite;
        Context.DiscoveryAccounts.CollectionChanged -= RefreshFavorite;
        Navigation.PropertyChanged -= OnNavigationChanged;
        _visualEffectsSubscription.Dispose();
        Context.DecoderControls.Dispose();
        if (_searchPage is not null) _searchPage.PropertyChanged -= OnSearchChanged;
        await base.DisposeAsync();
        await Context.Updates.DisposeAsync();
        IsQueueOpen = false;
        if (QueueDrawer is not null) await QueueDrawer.DisposeAsync();
        await Playback.FinishFeedbackAsync();
        await Navigation.DisposeAsync();
        await Playback.DisposeAsync();
    }
}
