using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Application.Library;
using LemonNeo.Application.Providers;
using LemonNeo.Audio;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaylistEditingTests
{
    [Fact]
    public async Task OwnedOnlinePlaylistEditsRoundTripAndAliasCrossServiceFavorites()
    {
        using var fixture = new Fixture();
        var native = Native("m1");
        fixture.Provider.AddRemote("p1", "Trips", Native("m0"));
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        var mirrorId = mirror.Id;
        Assert.True(fixture.Sync.IsOnlineEditable(mirrorId));
        Assert.True(fixture.Sync.IsEditable(mirrorId));
        Assert.True(fixture.Sync.GetMirror(mirrorId)!.IsEditable);
        Assert.Same(mirror, await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1"));

        var source = NeteaseSource() with { ExternalIdentities = [.. NeteaseSource().ExternalIdentities,
            native.ExternalIdentities[0]] };
        var added = await fixture.Sync.AddTracksAsync(mirrorId, [source]);
        Assert.True(added.Succeeded);
        Assert.True(added.LocalRefreshed);
        Assert.Equal(["m0", "m1"], mirror.Items.Select(item => item.Track.Id.RemoteId));
        Assert.Equal("m1", Assert.Single(fixture.Provider.Added).Id.RemoteId);
        Assert.True(TrackIdentity.Matches(mirror.Items[^1].Track, source));
        Assert.True(TrackIdentity.Contains(mirror, source));

        var itemId = mirror.Items[^1].Id;
        var removed = await fixture.Sync.RemoveItemsAsync(mirrorId, [itemId]);
        Assert.True(removed.Succeeded);
        Assert.Equal("m0", Assert.Single(mirror.Items).Track.Id.RemoteId);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Removed).Id.RemoteId);

        var updated = await fixture.Sync.UpdateOnlinePlaylistAsync(mirrorId, "Renamed", "New description");
        Assert.True(updated.Succeeded);
        Assert.Equal("Renamed", mirror.Name);
        Assert.Equal("New description", mirror.Description);
        Assert.Equal("Renamed", fixture.Provider.Remotes["p1"].Name);

        var deleted = await fixture.Sync.DeleteOnlinePlaylistAsync(mirrorId);
        Assert.True(deleted.Succeeded);
        Assert.DoesNotContain(fixture.Library.Current.Playlists, playlist => playlist.Id == mirrorId);
        Assert.DoesNotContain(fixture.Provider.Remotes.Keys, id => id == "p1");
        Assert.Null(fixture.Sync.GetMirror(mirrorId));
        Assert.False(fixture.Sync.IsOnlineEditable(mirrorId));
    }

    [Fact]
    public async Task ForeignTrackWithoutNativeIdsUsesConfidentMetadataMatchAndRemainsRecognisable()
    {
        using var fixture = new Fixture(withMetadata: true);
        var native = Native("m1");
        fixture.Provider.Catalog.Add(native);
        fixture.Provider.AddRemote("p1", "Trips");
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        var source = NeteaseSource();
        var outcome = await fixture.Sync.AddTracksAsync(mirror.Id, [source]);
        Assert.True(outcome.Succeeded);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Added).Id.RemoteId);
        var stored = Assert.Single(mirror.Items).Track;
        Assert.Equal(new MusicItemId("qqmusic", "m1"), stored.Id);
        Assert.True(TrackIdentity.Matches(stored, source));

        var other = new Track { Id = new("local", "unmatched"), Title = "Different song" };
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Sync.AddTracksAsync(mirror.Id, [other]));
        Assert.Single(fixture.Provider.Added);
    }

    [Theory]
    [InlineData("自己☆推し feat.栗田りん&須佐乃みあ(CV:立花日菜&佐倉綾音)")]
    [InlineData("自己☆推し feat. 栗田りん＆須佐乃みあ（ＣＶ：立花日菜＆佐倉綾音）")]
    [InlineData("自己☆推し ft. 立花日菜 & 佐倉綾音")]
    public async Task FeaturedCreditsUseTheShortTitleAndMatchTheVocalRecording(string title)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        provider.RequiredKeyword = "自己☆推し";
        provider.Catalog.Add(Vocal() with
        {
            Id = new(provider.Id, "instrumental"), Title = "自己☆推し (Instrumental)",
            Artists = LocalSong().Artists, Duration = LocalSong().Duration
        });
        provider.Catalog.Add(Vocal());
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        var source = LocalSong() with { Title = title };
        var outcome = await fixture.Sync.AddTracksAsync(playlist.Id, [source]);
        Assert.Equal(1, outcome.Modified);
        Assert.True(outcome.LocalRefreshed);
        Assert.Equal(Vocal().Id, Assert.Single(provider.Added).Id);
        Assert.Contains("自己☆推し", provider.Searches);
        Assert.InRange(provider.Searches.Count, 1, 2);
        Assert.True(TrackIdentity.Contains(playlist, source));
        Assert.Equal(title, source.Title);
        Assert.Single(source.Artists);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullTitleFallbackMustRetainTheFeaturedPerformer(bool hasCredit)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        const string title = "A Very Long Title For A Duet";
        var source = LocalSong() with { Title = title + " ft. G" };
        provider.Catalog.Add(source with { Id = new(provider.Id, "m1"), Title = hasCredit ? source.Title : title });
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        if (hasCredit)
        {
            await fixture.Sync.AddTracksAsync(playlist.Id, [source]);
            Assert.Equal("m1", Assert.Single(provider.Added).Id.RemoteId);
        }
        else
        {
            await Assert.ThrowsAsync<ProviderException>(() => fixture.Sync.AddTracksAsync(playlist.Id, [source]));
            Assert.Empty(provider.Added);
        }
    }

    [Fact]
    public async Task ExistingCreditedRecordingOnlyLinksTheLocalSongAndDoesNotRequireASearch()
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes", Vocal());
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        var result = await fixture.Sync.AddTracksAsync(playlist.Id, [LocalSong()]);
        Assert.Equal(0, result.Modified);
        Assert.Empty(provider.Searches);
        Assert.Empty(provider.Added);
        Assert.Empty(provider.Removed);
        Assert.True(TrackIdentity.Contains(playlist, LocalSong()));
        Assert.Equal(Vocal().Id, Assert.Single(playlist.Items).Track.Id);
    }

    [Theory]
    [InlineData("wrongArtist")]
    [InlineData("instrumental")]
    [InlineData("longerVersion")]
    [InlineData("sourceLive")]
    [InlineData("ambiguous")]
    public async Task ShortTitleCannotAuthorizeAnUncertainPlaylistWrite(string reason)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        var source = LocalSong();
        if (reason == "sourceLive") source = source with { Title = source.Title + " (Live)" };
        provider.Catalog.Add(reason switch
        {
            "wrongArtist" => Vocal() with { Artists = LocalSong().Artists },
            "instrumental" => Vocal() with { Title = "自己☆推し (Instrumental)" },
            "longerVersion" => Vocal() with { Duration = TimeSpan.FromSeconds(213) },
            _ => Vocal()
        });
        if (reason == "ambiguous") provider.Catalog.Add(Vocal() with { Id = new(provider.Id, "other") });
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Sync.AddTracksAsync(playlist.Id, [source]));
        Assert.Empty(provider.Added);
        Assert.Empty(playlist.Items);
        Assert.InRange(provider.Searches.Count, 1, 2);
    }

    private static Track LocalSong() => new()
    {
        Id = new("local", "example"), Title = "自己☆推し feat.栗田りん&須佐乃みあ(CV:立花日菜&佐倉綾音)",
        Album = new() { Title = "【mora限定盤】自己☆推し ミニトーク付き" },
        Artists = [new() { Name = "MARUMOCHI from HoneyWorks" }], Duration = TimeSpan.FromSeconds(202.987)
    };

    private static Track Vocal() => Native("vocal") with
    {
        Title = "自己☆推し", Album = new() { Title = "自己☆推し" }, Duration = TimeSpan.FromSeconds(202),
        Artists = [new() { Name = "MARUMOCHI from HoneyWorks" }, new() { Name = "立花日菜" }, new() { Name = "佐倉綾音" }]
    };

    [Fact]
    public async Task CreatingAndLinkingOnlyAcceptOwnedPlaylistsAndProperAccount()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("m1"));
        fixture.Provider.AddRemote("followed", "Followed", false, Native("m2"));
        var editable = await fixture.Sync.GetEditableRemotePlaylistsAsync();
        Assert.Equal("p1", Assert.Single(editable).Summary.Id);
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "followed"));

        var created = await fixture.Sync.CreateOnlinePlaylistAsync(fixture.Provider.Id, "New", "Description");
        Assert.Equal("New", created.Name);
        Assert.Equal("Description", created.Description);
        Assert.True(fixture.Sync.IsOnlineEditable(created.Id));
        Assert.Equal(3, fixture.Provider.Remotes.Count);

        fixture.Provider.State = new AuthenticationState(true, "Other", "other");
        Assert.False(fixture.Sync.IsOnlineEditable(created.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sync.AddTracksAsync(created.Id, [Native("m3")]));
        Assert.Empty(fixture.Provider.Added);
    }

    [Fact]
    public async Task FailedRemoteWriteLeavesLocalMirrorAndLocalPlaylistsCannotUseTheOnlinePath()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("m1"));
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        fixture.Provider.FailAdd = true;
        await Assert.ThrowsAsync<ProviderException>(() =>
            fixture.Sync.AddTracksAsync(mirror.Id, [Native("m2")]));
        Assert.Single(mirror.Items);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Remotes["p1"].Tracks).Id.RemoteId);

        var local = fixture.Playlists.Create("Local");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sync.UpdateOnlinePlaylistAsync(local.Id, "Nope", null));
        Assert.Empty(fixture.Provider.CreatedOrUpdated);
    }

    [Fact]
    public async Task FavoriteMirrorCanChangeTracksButCannotRenameOrDeleteTheRemoteList()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("likes", "Likes", false);
        var old = fixture.Provider.Remotes["likes"];
        var mirror = fixture.Sync.ImportRemote(old, "account");
        Assert.False(fixture.Sync.CanEditMembership(mirror.Id));
        fixture.Provider.Remotes["likes"] = old with { IsFavorites = true };

        var target = Assert.Single(await fixture.Sync.GetEditableRemotePlaylistsAsync());
        Assert.True(target.Summary.IsFavorites);
        Assert.Same(mirror, await fixture.Sync.LinkEditableAsync(target.ProviderId, target.Summary.Id,
            expectedAccountId: target.AccountId));
        Assert.True(fixture.Sync.CanEditMembership(mirror.Id));
        Assert.False(fixture.Sync.IsOnlineEditable(mirror.Id));
        var result = await fixture.Sync.AddTracksAsync(mirror.Id, [Native("a"), Native("a")]);
        Assert.Equal(1, result.Modified);
        Assert.True(result.LocalRefreshed);
        Assert.Equal(0, (await fixture.Sync.AddTracksAsync(mirror.Id, [Native("a")])).Modified);
        Assert.Single(fixture.Provider.Added);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Sync.DeleteOnlinePlaylistAsync(mirror.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sync.UpdateOnlinePlaylistAsync(mirror.Id, "Renamed", null));
        await fixture.Sync.RemoveItemsAsync(mirror.Id, [Assert.Single(mirror.Items).Id]);
        Assert.Empty(mirror.Items);
        Assert.Empty(fixture.Provider.Remotes["likes"].Tracks);
    }

    [Fact]
    public async Task StalePickerCannotLinkAnotherAccountsPlaylistWithTheSameId()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips");
        var target = Assert.Single(await fixture.Sync.GetEditableRemotePlaylistsAsync());
        fixture.Provider.State = new AuthenticationState(true, "Other", "other");
        await Assert.ThrowsAsync<ProviderException>(() =>
            fixture.Sync.LinkEditableAsync(target.ProviderId, target.Summary.Id, expectedAccountId: target.AccountId));
        Assert.Empty(fixture.Library.Current.Mirrors);
        Assert.Empty(fixture.Provider.Added);
    }

    [Fact]
    public async Task SuccessfulResponseWithStaleMembershipDoesNotConfirmTheEdit()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("old"));
        var playlist = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        fixture.Provider.IgnoreWrite = true;
        var added = await fixture.Sync.AddTracksAsync(playlist.Id, [Native("new")]);
        Assert.False(added.LocalRefreshed);
        var removed = await fixture.Sync.RemoveItemsAsync(playlist.Id, [Assert.Single(playlist.Items).Id]);
        Assert.False(removed.LocalRefreshed);
        Assert.Equal("old", Assert.Single(playlist.Items).Track.Id.RemoteId);
    }

    [Fact]
    public void DifferentKugouEditionsSharingAHashAreNotTheSameSong()
    {
        Track Edition(string id) => new()
        {
            Id = new("kugou", id), Title = "Same name",
            ExternalIds = [new("kugou", id, "song-id"), new("kugou", "same", "audio-hash")]
        };
        Assert.False(TrackIdentity.Matches(Edition("1"), Edition("2")));
        var index = new TrackIdentity.Index([Edition("1")]);
        Assert.False(index.Contains(Edition("2")));
        Assert.True(index.Contains(Edition("1")));
    }

    private static Track NeteaseSource() => new()
    {
        Id = new("netease", "n1"), Title = "Song",
        Artists = [new ArtistRef { Name = "Artist" }], Duration = TimeSpan.FromMinutes(3),
        ExternalIdentities = [new([new("netease", "n1", "song-id")])]
    };

    private static Track Native(string id) => new()
    {
        Id = new("qqmusic", id), Title = "Song",
        Artists = [new ArtistRef { Name = "Artist" }], Duration = TimeSpan.FromMinutes(3),
        ExternalIdentities = [new([new("qqmusic", id, "song-mid"), new("qqmusic", id, "song-id")])]
    };

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LemonNeo-edit-tests", Guid.NewGuid().ToString("N"));
        public EditableProvider Provider { get; } = new();
        public LibraryService Library { get; }
        public PlaylistService Playlists { get; }
        public PlaylistSyncService Sync { get; }

        public Fixture(bool withMetadata = false)
        {
            Directory.CreateDirectory(Root);
            Library = new(new MemoryRepository());
            Playlists = new(Library, new FractionalPlaylistOrderingService());
            var registry = new Registry(Provider);
            var folders = new FolderImportService(AudioFormats.Extensions, Playlists, () => Root,
                NullLogger<FolderImportService>.Instance);
            var metadata = withMetadata ? new MetadataService(registry, new TrackLookupService(registry)) : null;
            Sync = new PlaylistSyncService(Library, Playlists, new ImportService(registry, Playlists), folders, registry,
                metadata);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class MemoryRepository : ILibraryRepository
    {
        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MusicLibrary> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new MusicLibrary());
        public Task SaveAsync(LibrarySaveSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class Registry(EditableProvider provider) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers => [provider];
        public IMusicProvider? Get(string providerId) => providerId == provider.Id ? provider : null;
    }

    private sealed class EditableProvider : IEditablePlaylistProvider, ISearchProvider, ICatalogProvider
    {
        private int _nextId;
        public string Id => "qqmusic";
        public ProviderDescriptor Descriptor => new("QQ Music", "Editing tests");
        public AuthenticationState State { get; set; } = new(true, "User", "account");
        public Dictionary<string, RemotePlaylist> Remotes { get; } = [];
        public List<Track> Added { get; } = [];
        public List<Track> Removed { get; } = [];
        public List<Track> Catalog { get; } = [];
        public string? RequiredKeyword { get; set; }
        public List<string> Searches { get; } = [];
        public List<string> CreatedOrUpdated { get; } = [];
        public bool FailAdd { get; set; }
        public bool IgnoreWrite { get; set; }

        public void AddRemote(string id, string name, params Track[] tracks) => AddRemote(id, name, true, tracks);

        public void AddRemote(string id, string name, bool editable, params Track[] tracks) =>
            Remotes[id] = new RemotePlaylist
            {
                Id = id, ProviderId = Id, Name = name, Tracks = tracks, IsComplete = true,
                IsEditable = editable, IsFavorites = false
            };

        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Remotes.GetValueOrDefault(playlistId));

        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
            CancellationToken cancellationToken = default) => Verify(userId) is { } error
            ? Task.FromException<IReadOnlyList<RemotePlaylistSummary>>(error)
            : Task.FromResult<IReadOnlyList<RemotePlaylistSummary>>(Remotes.Values
                .Where(item => item.IsEditable || item.IsFavorites).Select(Summary).ToArray());

        public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException<RemotePlaylistSummary>(error);
            CreatedOrUpdated.Add("create");
            var id = $"created{++_nextId}";
            Remotes[id] = new RemotePlaylist
            {
                Id = id, ProviderId = Id, Name = name, Description = description, IsComplete = true, IsEditable = true
            };
            return Task.FromResult(Summary(Remotes[id]));
        }

        public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (!Remotes.TryGetValue(playlistId, out var playlist) || !playlist.IsEditable)
                return Task.FromException(new ProviderException("Not owned"));
            CreatedOrUpdated.Add("update");
            Remotes[playlistId] = playlist with { Name = name, Description = description };
            return Task.CompletedTask;
        }

        public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            Remotes.Remove(playlistId);
            return Task.CompletedTask;
        }

        public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (FailAdd) return Task.FromException(new ProviderException("Rejected"));
            if (IgnoreWrite) return Task.CompletedTask;
            Added.AddRange(tracks);
            var playlist = Remotes[playlistId];
            Remotes[playlistId] = playlist with { Tracks = [.. playlist.Tracks, .. tracks] };
            return Task.CompletedTask;
        }

        public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (IgnoreWrite) return Task.CompletedTask;
            Removed.AddRange(tracks);
            var playlist = Remotes[playlistId];
            Remotes[playlistId] = playlist with
            {
                Tracks = playlist.Tracks.Where(track => tracks.All(item => item.Id != track.Id)).ToArray()
            };
            return Task.CompletedTask;
        }

        private ProviderException? Verify(string userId) =>
            State.IsAuthenticated && State.UserId == userId ? null : new ProviderException("Wrong account");

        private static RemotePlaylistSummary Summary(RemotePlaylist playlist) =>
            new(playlist.Id, playlist.Name, playlist.Tracks.Count)
            {
                ArtworkUri = playlist.ArtworkUri, IsEditable = playlist.IsEditable, IsFavorites = playlist.IsFavorites
            };

        public IReadOnlyCollection<string> SearchNamespaces => [Id];

        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            Searches.Add(request.Keyword);
            if (RequiredKeyword is not null && request.Keyword != RequiredKeyword)
                return Task.FromResult(new SearchResult(Id, []));
            return Task.FromResult(new SearchResult(Id, Catalog.Concat(Remotes.Values.SelectMany(item => item.Tracks))
                .DistinctBy(track => track.Id).ToArray()));
        }

        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Album>>([]);
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Artist>>([]);
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AlbumDetail?>(null);
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Artist?>(null);
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
