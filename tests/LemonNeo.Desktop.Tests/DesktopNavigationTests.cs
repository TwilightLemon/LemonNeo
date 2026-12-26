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
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Online;
using LemonNeo.Desktop.ViewModels.Search;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class DesktopNavigationTests
{
    [Fact]
    public Task PublicPlaylistSearchPreservesDuplicatesAndLinksToTheRightAccount() => WithNavigation(async (nav, _) =>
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
        Assert.Contains("Kugou Music", search.PlaybackLoginHint);
        search.SelectedKind = search.Kinds.Single(option => option.Kind == SearchKind.Playlist);
        await (search.SearchCommand.ExecutionTask ?? Task.CompletedTask);
        var hit = Assert.Single(search.CatalogResults);
        Assert.Equal("Morning", hit.Name);
        await nav.OpenCatalogItemAsync(hit);
        var detail = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Equal(2, detail.Tracks.Count);
        Assert.True(detail.CanImport);
        await detail.SignInForPlaybackCommand.ExecuteAsync(null);
        Assert.Equal("kugou", Assert.IsType<AccountsViewModel>(nav.Current).SelectedService?.Id);
        await nav.GoBackAsync();
        Assert.Equal(2, detail.Tracks.Count);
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
        var controls = nav.Host.GetVisualDescendants().OfType<Control>().ToArray();
        Assert.True(controls.Single(c => c.Name == "TrackList").IsEffectivelyVisible);
        var more = controls.Single(c => c.Name == "LoadMoreTracks");
        Assert.True(more.IsEffectivelyVisible);
        await artist.LoadMoreCommand.ExecuteAsync(null);
        nav.Host.UpdateLayout();
        Assert.False(more.IsEffectivelyVisible);
        Assert.Equal(["Song", "Second"], artist.Tracks.Select(row => row.Track.Title));
        await nav.OpenCatalogItemAsync(new(SearchKind.Artist, new MusicItemId("kugou", "10"), "Singer"));
        var empty = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.True(empty.ShowEmptyArtist);
        Assert.False(empty.CanPlay);
        await nav.GoBackAsync();
        Assert.Equal(2, artist.Tracks.Count);
    }, providers: [new GuestCatalogue()]);

    private sealed class GuestCatalogue : IMusicProvider, ISearchProvider, IPlaylistSearchProvider,
        ICatalogProvider, IArtistTrackProvider,
        IAuthenticationProvider, IPlaybackProvider
    {
        private static readonly Track Song = new() { Id = new("kugou", "42"), Title = "Song" };
        public string Id => "kugou";
        public ProviderDescriptor Descriptor => new("Kugou Music", "Test catalogue");
        public AuthenticationState State => new(false);
        public string? SignedOutAccountId => Id;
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
            Task.FromResult<Artist?>(new Artist { Id = new(Id, artistId), Name = "Singer" });
        public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, CancellationToken cancellationToken) =>
            Task.FromResult(artistId == "10" ? new ArtistTrackPage([], false) : page == 1
                ? new ArtistTrackPage([Song], true)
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

    private static async Task WithNavigation(Func<DesktopNavigation, Guid[], Task> test, bool reduceMotion = true,
        IEnumerable<IMusicProvider>? providers = null)
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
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
