using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Online;
using LemonNeo.Desktop.ViewModels.Search;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class DesktopNavigationTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task PublicPlaylistSearchPreservesDuplicatesWithoutSigningIn() => WithNavigation(async (nav, _) =>
    {
        await nav.NavigateAsync(DesktopRoutes.Online);
        var online = Assert.IsType<OnlineViewModel>(nav.Current);
        Assert.True(online.NeedsLogin);
        Assert.False(online.CanBrowseRemote);
        await nav.NavigateAsync(DesktopRoutes.Search);
        var search = Assert.IsType<SearchViewModel>(nav.Current);
        search.SearchQuery = "Morning";
        await search.SearchAsync();
        Assert.Single(search.Tracks);
        search.SelectedKind = search.Kinds.Single(option => option.Kind == SearchKind.Playlist);
        await (search.SearchCommand.ExecutionTask ?? Task.CompletedTask);
        var hit = Assert.Single(search.CatalogResults);
        Assert.Equal("Morning", hit.Name);
        await nav.OpenCatalogItemAsync(hit);
        var detail = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal(2, detail.Tracks.Count);
        Assert.True(detail.CanImport);
        await nav.GoBackAsync();
        Assert.Equal(hit, Assert.Single(search.CatalogResults));
    }, providers: [new GuestCatalogue()]);

    [Fact]
    public Task ArtistPageShowsSongsAndAppendsWithoutDuplicates() => WithNavigation(async (nav, _) =>
    {
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "9"), "Singer"));
        nav.Host.UpdateLayout();
        var artist = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal("Singer", artist.PageTitle);
        Assert.Equal("Song", Assert.Single(artist.Tracks).Track.Title);
        Assert.True(artist.CanPlay);
        Assert.True(artist.CanImport);
        Assert.True(artist.HasMoreTracks);
        Assert.Equal(2, artist.ArtistTotal);
        var controls = nav.Host.GetVisualDescendants().OfType<Control>().ToArray();
        Assert.True(controls.Single(c => c.Name == "TrackList").IsEffectivelyVisible);
        Assert.False(artist.CanLoadMore);
        await artist.ShowAllSongsCommand.ExecuteAsync(null);
        artist = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.True(artist.CanLoadMore);
        await artist.LoadMoreAsync();
        nav.Host.UpdateLayout();
        Assert.False(artist.CanLoadMore);
        Assert.Equal(2, artist.ArtistTotal);
        Assert.Equal(["Song", "Second"], artist.Tracks.Select(row => row.Track.Title));
        artist.Filter = "Second";
        artist.RestoreNavigationState(artist.CaptureNavigationState());
        Assert.Single(artist.Tracks);
        await artist.ImportCommand.ExecuteAsync(null);
        var imported = Assert.Single(artist.Playlists, playlist => playlist.Name == "Singer");
        Assert.Equal("Second", Assert.Single(imported.Items).Track.Title);
        artist.Filter = "";
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "10"), "Singer"));
        var empty = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.True(empty.ShowEmptyArtist);
        Assert.False(empty.CanPlay);
        await nav.GoBackAsync();
        Assert.Equal(2, artist.Tracks.Count);
    }, providers: [new GuestCatalogue()]);

    [Fact]
    public Task ArtistPageCanContinuePastOverlappingResults() => WithNavigation(async (nav, _) =>
    {
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "11"), "Singer"));
        await Assert.IsType<CatalogDetailViewModel>(nav.Current).ShowAllSongsCommand.ExecuteAsync(null);
        var artist = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        await artist.LoadMoreAsync();
        Assert.Single(artist.Tracks);
        Assert.True(artist.HasMoreTracks);
        await artist.LoadMoreAsync();
        Assert.Equal(["Song", "Second"], artist.Tracks.Select(row => row.Track.Title));
        Assert.False(artist.HasMoreTracks);
    }, providers: [new GuestCatalogue()]);

    [Fact]
    public Task ArtistPageSwitchesOnlyAfterSelectionAndKeepsTheOriginalCatalog() => WithNavigation(async (nav, _) =>
    {
        nav.Host.Width = 570;
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "9"), "Singer"));
        var artist = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        nav.Host.UpdateLayout();
        var controls = nav.Host.GetVisualDescendants().OfType<Control>().ToArray();
        var button = Assert.IsType<Button>(controls.Single(c => c.Name == "OtherPlatforms"));
        Assert.True(button.IsEffectivelyVisible);
        Assert.Equal("Kugou Music", button.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "ArtistPlatform").Text);
        Assert.Same(button, controls.OfType<PageHeader>().Single().Actions);
        var biography = controls.OfType<Expander>().Single(c => c.Name == "BiographyPanel");
        Assert.False(biography.IsExpanded);
        var body = Assert.IsType<SelectableTextBlock>(biography.Content);
        Assert.False(body.IsVisible);
        biography.IsExpanded = true;
        nav.Host.UpdateLayout();
        Assert.True(body.IsVisible);
        Assert.Equal(artist.Biography, body.Text);
        Assert.Empty(artist.OtherArtists);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        Assert.Equal(["Singer", "Singer Band"], artist.OtherArtists.Select(item => item.Name));
        var candidate = artist.OtherArtists[0];
        Assert.Equal(new MusicItemId("legacy", "7"), candidate.Id);
        Assert.Same(artist, nav.Current);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        content.UpdateLayout();
        var results = content.GetVisualDescendants().OfType<ItemsControl>().Single();
        Assert.Same(candidate, results.Items[0]);
        flyout.Hide();
        await artist.OpenOtherArtistCommand.ExecuteAsync(candidate);
        var other = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal("Legacy", other.ArtistPlatform);
        Assert.Equal("Collaboration", Assert.Single(other.Tracks).Track.Title);
        Assert.False(other.HasMoreTracks);
        Assert.Null(other.ArtistTotal);
        Assert.Null(other.CreateArtistList(false).PageSummary);
        await nav.GoBackAsync();
        Assert.Same(artist, nav.Current);
        Assert.Single(artist.Tracks);
    }, providers: [new GuestCatalogue(), new SearchOnlyCatalogue()]);

    [Fact]
    public Task SearchPagesRetryFailedSourceAndStopRepeatedBatches()
    {
        var a = new PagedSearch("a");
        var b = new PagedSearch("b");
        return WithNavigation(async (nav, _) =>
        {
            await nav.NavigateAsync(DesktopRoutes.Search);
            var search = Assert.IsType<SearchViewModel>(nav.Current);
            search.SearchQuery = "demo";
            await search.SearchAsync();
            Assert.Equal(40, search.Tracks.Count);
            var scroll = Scroll(nav);
            scroll.ScrollToEnd();
            nav.Host.UpdateLayout();
            await Task.Delay(420);
            Assert.Equal(41, search.Tracks.Count);
            Assert.True(search.CanLoadMore);
            await search.LoadMoreAsync();
            Assert.Equal(42, search.Tracks.Count);
            Assert.False(search.CanLoadMore);
            Assert.Equal([1, 2], a.Pages);
            Assert.Equal([1, 2, 2], b.Pages);
            search.SearchQuery = "repeat";
            await search.SearchAsync();
            await search.LoadMoreAsync();
            Assert.Equal(40, search.Tracks.Count);
            Assert.False(search.CanLoadMore);
        }, providers: [a, b]);
    }

    private sealed class PagedSearch(string id) : IMusicProvider, IPagedSearchProvider
    {
        public string Id => id;
        public ProviderDescriptor Descriptor => new(id, id);
        public int SearchPageSize => 20;
        public List<int> Pages { get; } = [];
        public IReadOnlyCollection<string> SearchNamespaces => [id];
        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
        {
            Pages.Add(request.Page);
            if (id == "b" && Pages.Count == 2) throw new HttpRequestException();
            var ids = request.Page == 1 || request.Keyword == "repeat" ? Enumerable.Range(1, request.Limit) : [20, 21];
            return Task.FromResult(new SearchResult(id, ids.Select(i =>
                new Track { Id = new(id, i.ToString()), Title = request.Keyword + i }).ToArray()));
        }
    }

    private sealed class SearchOnlyCatalogue : IMusicProvider, ICatalogProvider, ISearchProvider
    {
        public string Id => "legacy";
        public ProviderDescriptor Descriptor => new("Legacy", "Test catalogue");
        public IReadOnlyCollection<string> SearchNamespaces => [Id];
        private readonly Artist _artist = new() { Id = new("legacy", "7"), Name = "Singer" };
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<Artist>>(request.Keyword == _artist.Name
                ? [new Artist { Id = new(Id, "3"), Name = "Singer Band" }, _artist, _artist] : []);
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken)
            => Task.FromResult(artistId == _artist.Id.RemoteId ? _artist : null);
        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new SearchResult(Id, [
                new Track { Id = new(Id, "91"), Title = "Namesake", Artists = [new() { Name = "Singer", Id = new(Id, "8") }] },
                new Track { Id = new(Id, "92"), Title = "Collaboration", Artists = [
                    new() { Name = "Guest" }, new() { Name = "Singer", Id = _artist.Id }] }
            ]));
        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    [Fact]
    public Task ArtistListUsesHeaderActionsAndPagesShortListsOnScroll() => WithNavigation(async (nav, _) =>
    {
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "9"), "Singer"));
        await Assert.IsType<CatalogDetailViewModel>(nav.Current).ShowAllSongsCommand.ExecuteAsync(null);
        var songs = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        var scroll = Scroll(nav);
        var header = nav.Host.GetVisualDescendants().OfType<PageHeader>().Single();
        Assert.Null(header.Description);
        Assert.Equal(string.Format(LanguageManager.GetCurrentValue(LanguageManager.Keys.ArtistCatalogTracks), 2), header.Summary);
        var buttons = header.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
        Assert.Equal(3, buttons.Length);
        Assert.Same(songs.PlayAllCommand, buttons[0].Command);
        Assert.Contains("icon", buttons[1].Classes);
        Assert.Contains("icon", buttons[2].Classes);
        Assert.Same(songs.ImportCommand, buttons[2].Command);
        var menu = Assert.IsType<MenuFlyout>(buttons[1].Flyout);
        menu.ShowAt(buttons[1]);
        var latest = menu.Items.OfType<MenuItem>().Single(option => Equals(option.CommandParameter, "latest"));
        Assert.Same(songs.SortSongsCommand, latest.Command);
        Assert.False(Assert.IsAssignableFrom<Control>(latest.Icon).IsVisible);
        menu.Hide();
        await songs.SortSongsCommand.ExecuteAsync("latest");
        Assert.True(songs.LatestTracks);
        menu.ShowAt(buttons[1]);
        Assert.True(Assert.IsAssignableFrom<Control>(latest.Icon).IsVisible);
        menu.Hide();
        Assert.Equal(0, scroll.ScrollBarMaximum.Y);
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(nav.Host));
        window.MouseWheel(new Avalonia.Point(320, 155), new Avalonia.Vector(0, -1));
        await Task.Delay(420);
        Assert.Equal(2, songs.Tracks.Count);
        var summary = header.Summary;
        songs.Filter = "Second";
        Assert.Equal(summary, header.Summary);
    }, providers: [new GuestCatalogue()]);

    [Fact]
    public Task ArtistPagePreviewsSortAndAutoPageIndependently() => WithNavigation(async (nav, _) =>
    {
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "20"), "Singer"));
        var overview = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal(5, overview.Tracks.Count);
        Assert.Equal(4, overview.AlbumCards.Count);
        Assert.Equal("Short biography", overview.Biography);
        await overview.SortSongsCommand.ExecuteAsync("latest");
        Assert.Equal("Latest 1", overview.Tracks[0].Title);
        Assert.Equal("Popular 1", overview.AlbumCards[0].Name);
        await overview.ShowAllSongsCommand.ExecuteAsync(null);
        var songs = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal(20, songs.Tracks.Count);
        var scroll = Scroll(nav);
        Assert.True(scroll.ScrollBarMaximum.Y > 0);
        scroll.ScrollToEnd();
        nav.Host.UpdateLayout();
        await Task.Delay(420);
        Assert.Equal(40, songs.Tracks.Count);
        Assert.True(songs.CanLoadMore);
        await Task.Delay(600);
        Assert.Equal(40, songs.Tracks.Count);
        await songs.SortSongsCommand.ExecuteAsync("popular");
        Assert.Equal("Popular 1", songs.Tracks[0].Title);
        Assert.Equal(20, songs.Tracks.Count);
        await nav.GoBackAsync();
        Assert.True(overview.LatestTracks);
        await overview.ShowAllAlbumsCommand.ExecuteAsync(null);
        var albums = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal(12, albums.AlbumCards.Count);
        await albums.SortAlbumsCommand.ExecuteAsync("latest");
        Assert.Equal("Latest 1", albums.AlbumCards[0].Name);
        scroll = Scroll(nav);
        var header = nav.Host.GetVisualDescendants().OfType<PageHeader>().Single();
        Assert.Null(header.Description);
        Assert.Equal(string.Format(LanguageManager.GetCurrentValue(LanguageManager.Keys.ArtistCatalogAlbums), 24), header.Summary);
        Assert.Equal(2, header.GetVisualDescendants().OfType<Button>().Count(button =>
            button.IsEffectivelyVisible && button.Command == albums.SortAlbumsCommand));
        Assert.True(scroll.ScrollBarMaximum.Y > 0);
        scroll.ScrollToEnd();
        nav.Host.UpdateLayout();
        await Task.Delay(450);
        Assert.Equal(24, albums.AlbumCards.Count);
        Assert.False(albums.CanLoadMore);
        await nav.GoBackAsync();
        Assert.False(overview.LatestAlbums);
    }, providers: [new GuestCatalogue()]);

    private sealed class GuestCatalogue : IMusicProvider, ISearchProvider, IPlaylistSearchProvider,
        ICatalogProvider, IArtistDiscographyProvider,
        IAuthenticationProvider, IPlaybackProvider
    {
        private static readonly Track Song = new() { Id = new("kugou", "42"), Title = "Song" };
        public string Id => "kugou";
        public ProviderDescriptor Descriptor => new("Kugou Music", "Test catalogue");
        public AuthenticationState State => new(false);
        public MusicIdScheme PrimaryIdScheme => new(Id, "audio-hash");
        public IReadOnlyCollection<string> SearchNamespaces => [Id];
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task SignOutAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new SearchResult(Id, [Song]));
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken) =>
            Task.FromResult<Artist?>(new Artist { Id = new(Id, artistId), Name = "Singer", Biography = "Short biography" });
        public Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort, CancellationToken cancellationToken) =>
            Task.FromResult(new ArtistAlbumPage(Enumerable.Range(1 + (page - 1) * 12, 12).Select(i =>
                new Album { Id = new(Id, i.ToString()), Title = $"{sort} {i}" }).ToArray(), page == 1, 24));
        public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort, CancellationToken cancellationToken) =>
            artistId != "20" ? GetArtistTracksAsync(artistId, page, cancellationToken) :
            Task.FromResult(new ArtistTrackPage(Enumerable.Range(1 + (page - 1) * 20, 20).Select(i =>
                Song with { Id = new(Id, i.ToString()), Title = $"{sort} {i}" }).ToArray(), page < 3) { TotalCount = 60 });
        public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, CancellationToken cancellationToken) =>
            artistId == "20" ? GetArtistTracksAsync(artistId, page, ArtistSort.Popular, cancellationToken) :
            Task.FromResult(artistId == "10" ? new ArtistTrackPage([], false) : artistId == "11" && page == 2
                ? new ArtistTrackPage([Song], true) : page == 1
                ? new ArtistTrackPage([Song], true) { TotalCount = 2 }
                : new ArtistTrackPage([Song, Song with { Id = new(Id, "43"), Title = "Second" }], false));
        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<RemotePlaylistSummary>> SearchPlaylistsAsync(SearchRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RemotePlaylistSummary>>([new("public:1", request.Keyword, 2)]);
        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken) =>
            Task.FromResult<RemotePlaylist?>(new RemotePlaylist
            {
                Id = playlistId, ProviderId = Id, Name = "Morning", Tracks = [Song, Song], IsComplete = true
            });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BackIsRestoredBeforeTheNextNavigation(bool reduceMotion) => WithNavigation(async (nav, ids) =>
    {
        await nav.NavigateAsync(DesktopRoutes.Library, ids[0]);
        Scroll(nav).Offset = new(0, 800);
        await nav.NavigateAsync(DesktopRoutes.Library);
        await nav.GoBackAsync();
        await nav.GoForwardAsync();
        await nav.GoBackAsync();
        Assert.Equal(800, Scroll(nav).Offset.Y);
    }, reduceMotion);

    [Fact]
    public Task ReopeningUsesLastPositionButHistoryKeepsEachVisit() => WithNavigation(async (nav, ids) =>
    {
        await nav.NavigateAsync(DesktopRoutes.Library, ids[0]);
        var original = Assert.IsType<LibraryViewModel>(nav.Current);
        original.SortBy(TrackSort.Title);
        Scroll(nav).Offset = new(0, 1250);
        foreach (var id in ids.Skip(1)) await nav.NavigateAsync(DesktopRoutes.Library, id);
        await nav.NavigateAsync(DesktopRoutes.Library, ids[0]);
        Assert.NotSame(original, nav.Current);
        Assert.Equal(1250, Scroll(nav).Offset.Y);
        Assert.Equal(TrackSort.Title, Assert.IsType<LibraryViewModel>(nav.Current).Sort);
        Scroll(nav).Offset = new(0, 345);
        foreach (var _ in ids) await nav.GoBackAsync();
        Assert.Equal(1250, Scroll(nav).Offset.Y);
        foreach (var _ in ids) await nav.GoForwardAsync();
        Assert.Equal(345, Scroll(nav).Offset.Y);
        await nav.GoBackAsync();
        await nav.NavigateAsync(DesktopRoutes.Library, ids[0]);
        Assert.False(nav.CanGoForward);
        Assert.Equal(345, Scroll(nav).Offset.Y);
    });

    [Fact]
    public Task SettingsRestoresItsSelectedTabAndOffset() => WithNavigation(async (nav, _) =>
    {
        TabControl Tabs() => nav.Host.GetVisualDescendants().OfType<TabControl>().Single();
        await nav.NavigateAsync(DesktopRoutes.Settings);
        nav.Host.UpdateLayout();
        Scroll(nav).Offset = new(0, 160);
        Tabs().SelectedIndex = 1;
        Scroll(nav).Offset = new(0, 280);
        await nav.NavigateAsync(DesktopRoutes.Library);
        await nav.GoBackAsync();
        Assert.Equal(1, Tabs().SelectedIndex);
        Assert.Equal(280, Scroll(nav).Offset.Y);
        Tabs().SelectedIndex = 0;
        Assert.Equal(160, Scroll(nav).Offset.Y);
    });

    [Fact]
    public Task DroppingForwardBranchReleasesEditorAndKeepsPlaylist() => WithNavigation(async (nav, ids) =>
    {
        await nav.NavigateAsync(DesktopRoutes.Library, ids[0]);
        var library = Assert.IsType<LibraryViewModel>(nav.Current);
        await nav.OpenEditorAsync(library.Tracks[0]);
        var editor = nav.Current;
        await nav.GoBackAsync();
        Assert.Same(library, nav.Current);
        await nav.GoForwardAsync();
        Assert.Same(editor, nav.Current);
        await nav.GoBackAsync();
        var count = nav.LoadedPageCount;
        await nav.NavigateAsync(DesktopRoutes.Library);
        Assert.False(nav.CanGoForward);
        Assert.Equal(count - 1, nav.LoadedPageCount);
    });

    [Fact]
    public Task HistoryIsBoundedAndRepeatedRequestsAreNoOps() => WithNavigation(async (nav, ids) =>
    {
        for (var i = 0; i < 25; i++)
        {
            var id = ids[1 + i % 2];
            await nav.NavigateAsync(DesktopRoutes.Library, id);
            await nav.NavigateAsync(DesktopRoutes.Library, id);
            Assert.Equal(Math.Min(20, i + 1), nav.HistoryEntryCount);
        }
        for (var i = 0; i < 20; i++) await nav.GoBackAsync();
        Assert.False(nav.CanGoBack);
        Assert.True(nav.CanGoForward);
        Assert.Equal(20, nav.HistoryEntryCount);
    });

    private static ScrollViewer Scroll(DesktopNavigation nav)
    {
        nav.Host.UpdateLayout();
        return nav.Host.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer =>
            viewer.IsEffectivelyVisible && (viewer.Classes.Contains("pageScroll") ||
                viewer.TemplatedParent is ListBox { Name: "TrackList" }));
    }

    private async Task WithNavigation(Func<DesktopNavigation, Guid[], Task> test, bool reduceMotion = true,
        IEnumerable<IMusicProvider>? providers = null)
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths, providers);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                var playback = host.Get<PlaybackSessionService>();
                await host.Settings.LoadAsync();
                settings.Apply<AppearancePreferences>(value => value with { ReduceMotion = reduceMotion });
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await playback.InitializeAsync();
                var playlists = host.Get<PlaylistService>();
                var ids = Enumerable.Range(0, 7).Select(i => playlists.Create($"Playlist {i}").Id).ToArray();
                for (var i = 0; i < 80; i++)
                    playlists.Add(ids[0], new Track { Id = new("test", i.ToString()), Title = $"Song {i}" });
                shell.SharedContext.IsInitialized = true;
                shell.SharedContext.RefreshLibrary();
                var window = new Window { Width = 950, Height = 530, Content = shell.Navigation.Host };
                window.Show();
                try { await test(shell.Navigation, ids); }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }
}
