using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Application.Library;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Plugin.AppleMusic.Tests;

public sealed partial class AppleMusicTests
{
    [Fact]
    public async Task PersonalPlaylistImportKeepsLibraryIdentityAndIndividualCatalogLinks()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var registry = new Registry(plugin);
        var library = new LibraryService(new MemoryRepository());
        var playlists = new PlaylistService(library, new FractionalPlaylistOrderingService());
        var folders = new FolderImportService(new HashSet<string>(), playlists, Path.GetTempPath,
            NullLogger<FolderImportService>.Instance);
        var sync = new PlaylistSyncService(library, playlists, new ImportService(registry, playlists), folders, registry);
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true }, Song);
        handler.Catalog = _ => $$"""{"data":[{{Collaboration}}]}""";
        var local = await sync.LinkEditableAsync(plugin.Id, "p.1");
        var track = Assert.Single(local.Items).Track;
        Assert.Equal("i.1", track.Id.RemoteId);
        Assert.Equal("123", Assert.Single(track.ExternalIdentities).GetValue("catalog-song-id"));
        Assert.Equal(["11", "22"], track.Artists.Select(artist => artist.Id?.RemoteId));
        Assert.Equal("33", track.Album?.Id?.RemoteId);
        Assert.Empty(handler.Writes);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task CrossServiceHeartRoundTripsThroughTheHostAndStopsWhenSignedOut()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var registry = new Registry(plugin);
        var library = new LibraryService(new MemoryRepository());
        var playlists = new PlaylistService(library, new FractionalPlaylistOrderingService());
        var folders = new FolderImportService(new HashSet<string>(), playlists, Path.GetTempPath,
            NullLogger<FolderImportService>.Instance);
        var sync = new PlaylistSyncService(library, playlists, new ImportService(registry, playlists), folders, registry);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        var editing = new PlaylistEditingService(sync, library, playlists, new PlaylistRecordingResolver(metadata));
        var favorites = new FavoriteService(library, playlists, sync, editing);

        handler.Library = _ => Detail(new { name = "Favorites", tags = new[] { "favorited" } },
            handler.Writes.LastOrDefault().Method == HttpMethod.Post ? Song : "");
        handler.Catalog = uri =>
        {
            if (uri.AbsolutePath == "/v1/catalog/cn/songs") return $$"""{"data":[{{CatalogSong}}]}""";
            Assert.Contains("types=songs", uri.Query);
            return """{"results":{"songs":{"data":[""" + CatalogSong + """]}}}""";
        };
        var source = new Track
        {
            Id = new MusicItemId(MusicIdNamespaces.QQMusic, "other-service-id"),
            Title = "One", Artists = [new ArtistRef { Name = "A" }], Album = new AlbumRef { Title = "LP" },
            Duration = TimeSpan.FromMilliseconds(150123)
        };
        var target = Assert.Single(await sync.GetEditableRemotePlaylistsAsync());
        var local = await sync.LinkEditableAsync(target.ProviderId, target.Summary.Id, expectedAccountId: target.AccountId);
        Assert.False(sync.IsOnlineEditable(local.Id));
        Assert.True(sync.CanEditMembership(local.Id));

        Task<FavoriteChange?> Toggle() => favorites.ToggleAsync(favorites.Inspect(local.Id, source),
            new FavoriteRequest(source), "Local", false, null, null, default);

        var added = await Toggle();
        Assert.True(added!.Outcome.LocalRefreshed);
        Assert.True(favorites.Inspect(local.Id, source).IsFavorite);
        Assert.Equal("i.1", Assert.Single(local.Items).Track.Id.RemoteId);
        Assert.Equal("/v1/me/favorites?ids[songs]=123", Uri.UnescapeDataString(Assert.Single(handler.Writes).Uri.PathAndQuery));

        var removed = await Toggle();
        Assert.True(removed!.Removed);
        Assert.True(removed.Outcome.LocalRefreshed);
        Assert.Empty(local.Items);
        Assert.False(favorites.Inspect(local.Id, source).IsFavorite);
        Assert.Equal(HttpMethod.Delete, handler.Writes.Last().Method);

        await plugin.SignOutAsync();
        Assert.Equal(FavoriteStatus.Unavailable, favorites.Inspect(local.Id, source).Status);
        Assert.Null(await Toggle());
        Assert.Equal(2, handler.Writes.Count);
        await plugin.ShutdownAsync(default);
    }

    private sealed class Registry(AppleMusicPlugin plugin) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers => [plugin];
        public IMusicProvider? Get(string providerId) => providerId == plugin.Id ? plugin : null;
    }

    private sealed class MemoryRepository : ILibraryRepository
    {
        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MusicLibrary> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new MusicLibrary());
        public Task SaveAsync(LibrarySaveSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
