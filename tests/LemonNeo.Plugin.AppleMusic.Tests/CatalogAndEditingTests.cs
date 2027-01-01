using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.AppleMusic.Tests;

public sealed partial class AppleMusicTests
{
    private const string CatalogSong = """
        {"id":"123","type":"songs","attributes":{"name":"One","artistName":"A","albumName":"LP","durationInMillis":150123},
         "relationships":{"artists":{"data":[{"type":"artists","id":"1","attributes":{"name":"A"}}]},
                          "albums":{"data":[{"type":"albums","id":"2"}]}}}
        """;

    private const string Collaboration = """
        {"id":"123","type":"songs","attributes":{"name":"One","artistName":"A & B, C","albumName":"LP"},
         "relationships":{"artists":{"data":[{"type":"artists","id":"11","attributes":{"name":"A & B"}},
                                              {"type":"artists","id":"22","attributes":{"name":"C"}}]},
                          "albums":{"data":[{"type":"albums","id":"33","attributes":{"name":"LP"}}]}}}
        """;

    [Fact]
    public async Task LibraryUsesNestedCatalogCreditsAndAlbumWithoutExtraLookup()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var song = $$$$"""
            {"type":"library-songs","id":"i.1","attributes":{"name":"My title","artistName":"A & B, C"},
             "relationships":{"artists":{"data":[{"type":"library-artists","id":"i.artist"}]},
                              "albums":{"data":[{"type":"library-albums","id":"i.album"}]},
                              "catalog":{"data":[{{{{Collaboration}}}}]}}}
            """;
        handler.Library = uri =>
        {
            Assert.Contains("include[songs]=artists,albums", Uri.UnescapeDataString(uri.Query));
            return Detail(new { name = "Mix" }, song);
        };
        var playlist = await plugin.GetPlaylistAsync("p.1");
        var track = Assert.Single(playlist!.Tracks);
        Assert.Equal("library-songs:i.1", Assert.Single(playlist.EntryKeys!));
        Assert.Equal("i.1", track.Id.RemoteId);
        Assert.Equal("My title", track.Title);
        Assert.Equal(["A & B", "C"], track.Artists.Select(artist => artist.Name));
        Assert.Equal(["11", "22"], track.Artists.Select(artist => artist.Id?.RemoteId));
        Assert.Equal("33", track.Album?.Id?.RemoteId);
        Assert.DoesNotContain(handler.Paths, path => path.StartsWith("/v1/catalog/"));

        handler.Catalog = uri => uri.AbsolutePath switch
        {
            "/v1/catalog/cn/artists/11" => """{"data":[{"type":"artists","id":"11","attributes":{"name":"A & B"}}]}""",
            "/v1/catalog/cn/artists/22" => """{"data":[{"type":"artists","id":"22","attributes":{"name":"C"}}]}""",
            "/v1/catalog/cn/albums/33" => """
                {"data":[{"type":"albums","id":"33","attributes":{"name":"LP","trackCount":0},
                 "relationships":{"tracks":{"data":[]}}}]}
                """,
            _ => throw new InvalidOperationException(uri.AbsoluteUri)
        };
        foreach (var artist in track.Artists)
            Assert.Equal(artist.Name, (await plugin.GetArtistAsync(artist.Id!.Value.RemoteId))!.Name);
        Assert.Equal("LP", (await plugin.GetAlbumAsync(track.Album!.Id!.Value.RemoteId))!.Album.Title);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task LibrarySongLookupUsesCatalogIdAndNeverExposesLibraryLinks()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => """
            {"data":[{"type":"library-songs","id":"i.1","attributes":{"name":"One","artistName":"A & B, C",
              "albumName":"LP","playParams":{"catalogId":"123"}},"relationships":{
              "artists":{"data":[{"type":"artists","id":"i.invalid","attributes":{"name":"A & B, C"}}]},
              "albums":{"data":[{"type":"albums","id":"i.invalid"}]}}}]}
            """;
        handler.Catalog = _ => throw new HttpRequestException("offline");
        var fallback = await plugin.GetTrackAsync("i.1");
        Assert.Null(Assert.Single(fallback!.Artists).Id);
        Assert.Null(fallback.Album!.Id);
        handler.Catalog = uri =>
        {
            Assert.Contains("ids=123&include=artists,albums", uri.Query);
            return $$"""{"data":[{{Collaboration}}]}""";
        };
        var resolved = await plugin.GetTrackAsync("i.1");
        Assert.Equal(["11", "22"], resolved!.Artists.Select(artist => artist.Id?.RemoteId));
        Assert.Equal("33", resolved.Album!.Id?.RemoteId);
        await plugin.ShutdownAsync(default);
    }

    private static ExternalMusicIdentity Identity(string id) =>
        new([AppleMusicClient.NativeSongId(id) ?? throw new ArgumentException(id)]);

    private static string Detail(object attributes, string songs = "") =>
        """{"data":[{"type":"library-playlists","id":"p.1","attributes":""" + JsonSerializer.Serialize(attributes)
        + ""","relationships":{"tracks":{"data":[""" + songs + """]}}}]}""";

    [Fact]
    public async Task CatalogSearchEscapesTextAndPreservesTheSongUsedForCrossServiceMatching()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = uri =>
        {
            if (uri.AbsolutePath == "/v1/catalog/cn/songs/123") return $$"""{"data":[{{CatalogSong}}]}""";
            Assert.Equal("/v1/catalog/cn/search", uri.AbsolutePath);
            Assert.Contains("term=A%26B%20%23", uri.Query);
            Assert.Contains("types=songs", uri.Query);
            Assert.Contains("offset=20", uri.Query);
            Assert.Contains("limit=20", uri.Query);
            return """{"results":{"songs":{"data":[""" + CatalogSong + """]}}}""";
        };
        Assert.IsAssignableFrom<ICatalogProvider>(plugin);
        var result = await plugin.SearchAsync(new SearchRequest(" A&B # ", 20, plugin.Id) { Page = 2 });
        var track = Assert.Single(result.Tracks);
        Assert.Equal(new MusicItemId(plugin.Id, "123"), track.Id);
        Assert.Equal("1", Assert.Single(track.Artists).Id?.RemoteId);
        Assert.Equal("2", track.Album?.Id?.RemoteId);
        Assert.Equal(plugin.GetNativePlaylistId("123"), Assert.Single(track.ExternalIds));
        Assert.Equal(track.Id, (await plugin.GetTrackAsync("123"))!.Id);
        Assert.Empty((await plugin.SearchAsync(new SearchRequest("test", 20, "other"))).Tracks);
        Assert.Null(plugin.GetNativePlaylistId("abc"));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ArtistProfileRequestsBiographyAndFallsBackToEditorialNotes()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = uri =>
        {
            Assert.Contains("extend=artistBio", uri.Query);
            return uri.AbsolutePath switch
            {
                "/v1/catalog/cn/artists/11" => """
                    {"data":[{"type":"artists","id":"11","attributes":{"name":"A",
                    "artistBio":"<p>A &amp; B<br/>An <i>artist</i>.</p><p>Second paragraph.</p>",
                    "editorialNotes":{"standard":"Short"}}}]}
                    """,
                "/v1/catalog/cn/artists/22" => """
                    {"data":[{"type":"artists","id":"22","attributes":{"name":"B","editorialNotes":{"standard":"Short"}}}]}
                    """,
                _ => throw new InvalidOperationException(uri.AbsoluteUri)
            };
        };
        Assert.Equal("A & B\nAn artist.\nSecond paragraph.", (await plugin.GetArtistAsync("11"))!.Biography);
        Assert.Equal("Short", (await plugin.GetArtistAsync("22"))!.Biography);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(ArtistSort.Popular, 1, "view/top-songs")]
    [InlineData(ArtistSort.Latest, 2, "songs")]
    public async Task ArtistListsUseIndependentServerPagesAndKeepCatalogLinks(ArtistSort sort, int page, string songsPath)
    {
        var (plugin, handler, _) = await SignedInAsync();
        var provider = Assert.IsAssignableFrom<IArtistDiscographyProvider>(plugin);
        handler.Catalog = uri =>
        {
            var query = Uri.UnescapeDataString(uri.Query);
            Assert.Contains("limit=20", query);
            Assert.Contains($"offset={(page - 1) * 20}", query);
            Assert.Equal(sort == ArtistSort.Latest, query.Contains("sort=-releaseDate"));
            if (uri.AbsolutePath == $"/v1/catalog/cn/artists/11/{songsPath}")
            {
                Assert.Contains("include[songs]=artists,albums", query);
                return $$"""{"data":[{{Collaboration}}],"next":"?offset=40"}""";
            }
            Assert.Equal("/v1/catalog/cn/artists/11/albums", uri.AbsolutePath);
            Assert.Contains("include[albums]=artists", query);
            return """
                {"data":[{"type":"albums","id":"33","attributes":{"name":"LP","releaseDate":"2025-04-12",
                    "artwork":{"url":"https://example.org/{w}x{h}.jpg"}},
                    "relationships":{"artists":{"data":[{"type":"artists","id":"11","attributes":{"name":"A"}}]}}}],
                 "meta":{"total":21}}
                """;
        };
        var songs = await provider.GetArtistTracksAsync("11", page, sort);
        Assert.True(songs.HasMore);
        var track = Assert.Single(songs.Tracks);
        Assert.Equal(["11", "22"], track.Artists.Select(a => a.Id?.RemoteId));
        var albums = await provider.GetArtistAlbumsAsync("11", page, sort);
        Assert.False(albums.HasMore);
        Assert.Equal(21, albums.TotalCount);
        var album = Assert.Single(albums.Albums);
        Assert.Equal(new MusicItemId(plugin.Id, "33"), album.Id);
        Assert.Equal(track.Album?.Id, album.Id);
        Assert.Equal("11", Assert.Single(album.Artists).Id?.RemoteId);
        Assert.Equal(new DateOnly(2025, 4, 12), album.ReleaseDate);
        Assert.Equal("https://example.org/600x600.jpg", album.ArtworkUri?.AbsoluteUri);
        Assert.Equal(2, handler.Paths.Count(path => path.StartsWith("/v1/catalog/")));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PublicArtistCatalogDistinguishesEmptyAndInvalidPages()
    {
        var plugin = new AppleMusicPlugin();
        var handler = new Handler { Catalog = _ => """{"data":[]}""" };
        await plugin.InitializeAsync(new TestPluginContext(), handler);
        Assert.Empty((await plugin.GetArtistTracksAsync("11", 1)).Tracks);
        Assert.Empty((await plugin.GetArtistAlbumsAsync("11", 1, ArtistSort.Popular)).Albums);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => plugin.GetArtistAlbumsAsync("11", 0, ArtistSort.Latest));
        handler.Catalog = _ => $$"""{"data":[{{CatalogSong}}]}""";
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetArtistAlbumsAsync("11", 1, ArtistSort.Latest));
        handler.Catalog = _ => """{"data":[],"next":"?offset=20"}""";
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetArtistTracksAsync("11", 1, ArtistSort.Latest));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PublicPlaylistIsBrowsableWithoutLoginAndCannotBeWritten()
    {
        var plugin = new AppleMusicPlugin();
        var handler = new Handler
        {
            Catalog = uri => uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal)
                ? """
                  {"results":{"playlists":{"data":[{"type":"playlists","id":"pl.1","attributes":{"name":"Mix"}}]}}}
                  """
                : """
                  {"data":[{"type":"playlists","id":"pl.1","attributes":{"name":"Mix","canEdit":true},
                   "relationships":{"tracks":{"data":[
                  """ + CatalogSong + """]}}}]}"""
        };
        await plugin.InitializeAsync(new TestPluginContext(), handler);
        var summary = Assert.Single(await plugin.SearchPlaylistsAsync(new SearchRequest("Mix")));
        var remote = await plugin.GetPlaylistAsync(summary.Id);
        Assert.True(remote!.IsComplete);
        Assert.False(remote.IsEditable);
        Assert.Equal("123", Assert.Single(remote.Tracks).Id.RemoteId);
        var account = (await LoginAsync(plugin))!.UserId!;
        await Assert.ThrowsAsync<ProviderException>(() => plugin.DeletePlaylistAsync(account, summary.Id));
        Assert.Empty(handler.Writes);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PickerUsesTagsAcrossPagesAndIgnoresReadOnlyAndGuestCollaborations()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = uri =>
        {
            Assert.Contains("extend[library-playlists]=tags", Uri.UnescapeDataString(uri.Query));
            return uri.Query.Contains("offset=")
                ? """
                  {"data":[
                    {"id":"p.fav","type":"library-playlists","attributes":{"name":"我的收藏","tags":["favorited"],"canEdit":true}},
                    {"id":"p.shared","type":"library-playlists","attributes":{"name":"Group","canEdit":true,"hasCollaboration":true}}
                  ]}
                  """
                : """
                  {"data":[
                    {"id":"p.own","type":"library-playlists","attributes":{"name":"Favorite Songs","canEdit":true}},
                    {"id":"p.followed","type":"library-playlists","attributes":{"name":"Followed","canEdit":false}}
                  ],"next":"/v1/me/library/playlists?offset=2"}
                  """;
        };
        var lists = await plugin.GetEditablePlaylistsAsync(plugin.State.UserId!);
        Assert.Equal(["p.own", "p.fav"], lists.Select(x => x.Id));
        Assert.True(lists[0].IsEditable);
        Assert.False(lists[0].IsFavorites);
        Assert.False(lists[1].IsEditable);
        Assert.True(lists[1].IsFavorites);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task CreateUpdateAndDeleteUseOnlyTheSelectedAccountAndEditablePlaylist()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true });
        handler.WriteStatus = HttpStatusCode.Created;
        handler.WriteResponse = handler.Library(new Uri("https://example.test/"));
        var created = await plugin.CreatePlaylistAsync(user, " Mix ", "My description");
        Assert.True(created.IsEditable);
        handler.WriteStatus = HttpStatusCode.NoContent;
        handler.WriteResponse = "";
        await plugin.UpdatePlaylistAsync(user, created.Id, "Updated", null);
        await plugin.DeletePlaylistAsync(user, created.Id);
        Assert.Equal([HttpMethod.Post, HttpMethod.Patch, HttpMethod.Delete], handler.Writes.Select(w => w.Method));
        Assert.Equal(Playlists, handler.Writes[0].Uri.AbsolutePath);
        Assert.Equal(Playlists + "/p.1", handler.Writes[1].Uri.AbsolutePath);
        Assert.Equal(Playlists + "/p.1", handler.Writes[2].Uri.AbsolutePath);
        var body = JsonSerializer.Deserialize<JsonElement>(handler.Writes[0].Body!).GetProperty("attributes");
        Assert.Equal("Mix", body.GetProperty("name").GetString());
        Assert.Equal("My description", body.GetProperty("description").GetString());
        Assert.Contains("Updated", handler.Writes[1].Body);
        Assert.Null(handler.Writes[2].Body);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReorderPreservesLibraryResourcesAndVideoKindsAndRejectsStaleOrder(bool favorites)
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        const string video = """{"id":"i.mv","type":"library-music-videos","attributes":{"name":"Video"}}""";
        var attributes = new { name = "Mix", canEdit = true, tags = favorites ? new[] { "favorited" } : [] };
        handler.Catalog = _ => $$"""{"data":[{{CatalogSong}}]}""";
        handler.Library = _ => Detail(attributes, Song + "," + video);
        var before = PlaylistOrderSnapshot.FromPlaylist((await plugin.GetPlaylistAsync("p.1"))!);
        var change = new PlaylistOrderChange(before, before.EntryKeys.Reverse().ToArray());
        Assert.Equal(PlaylistReorderResult.Accepted, await plugin.ReorderTracksAsync(user, "p.1", change));
        var write = Assert.Single(handler.Writes);
        Assert.Equal(HttpMethod.Put, write.Method);
        Assert.Equal(Playlists + "/p.1/tracks", write.Uri.AbsolutePath);
        var data = JsonSerializer.Deserialize<JsonElement>(write.Body!).GetProperty("data");
        Assert.Equal(["i.mv", "i.1"], data.EnumerateArray().Select(row => row.GetProperty("id").GetString()));
        Assert.Equal(["library-music-videos", "library-songs"],
            data.EnumerateArray().Select(row => row.GetProperty("type").GetString()));
        handler.Library = _ => Detail(attributes, video + "," + Song);
        Assert.Equal(PlaylistReorderResult.Conflict, await plugin.ReorderTracksAsync(user, "p.1", change));
        handler.Library = _ => Detail(new { name = "Mix", canEdit = false, tags = attributes.tags }, Song + "," + video);
        Assert.Equal(PlaylistReorderResult.ReadOnly, await plugin.ReorderTracksAsync(user, "p.1", change));
        Assert.Single(handler.Writes);
        handler.Library = _ => Detail(attributes, Song + "," + video);
        handler.WriteStatus = HttpStatusCode.Forbidden;
        Assert.Equal(PlaylistReorderResult.ReadOnly, await plugin.ReorderTracksAsync(user, "p.1", change));
        Assert.Equal(2, handler.Writes.Count);
        Assert.Single(handler.Paths, path => path == "/v1/catalog/cn/songs");
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task AccountAndCurrentPermissionsAreCheckedBeforeMutation()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        await Assert.ThrowsAsync<ProviderException>(() => plugin.CreatePlaylistAsync("other", "New", null));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AddTracksAsync("other", "p.1", [Identity("1")]));
        handler.Library = _ => Detail(new { name = "Mix", canEdit = false });
        await Assert.ThrowsAsync<ProviderException>(() => plugin.UpdatePlaylistAsync(user, "p.1", "New", null));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AddTracksAsync(user, "p.1", [Identity("1")]));
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true, canDelete = false });
        await Assert.ThrowsAsync<ProviderException>(() => plugin.DeletePlaylistAsync(user, "p.1"));
        Assert.Empty(handler.Writes);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MembershipUsesCatalogAndLibraryIdsAndRemovesTheActualLibraryMember()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true }, Song);
        await plugin.AddTracksAsync(user, "p.1", [Identity("123"), Identity("456"), Identity("456"), Identity("i.upload")]);
        var append = Assert.Single(handler.Writes);
        Assert.Equal(HttpMethod.Post, append.Method);
        Assert.Equal(Playlists + "/p.1/tracks", append.Uri.AbsolutePath);
        var data = JsonSerializer.Deserialize<JsonElement>(append.Body!).GetProperty("data");
        Assert.Equal(2, data.GetArrayLength());
        Assert.Equal("456", data[0].GetProperty("id").GetString());
        Assert.Equal("songs", data[0].GetProperty("type").GetString());
        Assert.Equal("library-songs", data[1].GetProperty("type").GetString());
        await plugin.RemoveTracksAsync(user, "p.1", [Identity("123")]);
        var removal = handler.Writes[1];
        Assert.Equal(HttpMethod.Delete, removal.Method);
        Assert.Contains("ids[library-songs]=i.1", Uri.UnescapeDataString(removal.Uri.Query));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task AmbiguousOrMissingMembersRejectTheWholeRemovalBeforeWriting()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true }, Song + "," + Song);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.RemoveTracksAsync(user, "p.1", [Identity("i.1")]));
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true }, Song);
        await Assert.ThrowsAsync<ProviderException>(() =>
            plugin.RemoveTracksAsync(user, "p.1", [Identity("i.1"), Identity("i.missing")]));
        Assert.Empty(handler.Writes);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task HeartsUseFavoritesEndpointAndNeverEditTheSystemPlaylist()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var user = plugin.State.UserId!;
        handler.Library = _ => Detail(new { name = "Liked", tags = new[] { "favorited" }, canEdit = true }, Song);
        handler.WriteStatus = HttpStatusCode.Accepted;
        await plugin.AddTracksAsync(user, "p.1", [Identity("999")]);
        await plugin.RemoveTracksAsync(user, "p.1", [Identity("i.1")]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.DeletePlaylistAsync(user, "p.1"));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.UpdatePlaylistAsync(user, "p.1", "Renamed", ""));
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], handler.Writes.Select(w => w.Method));
        Assert.Equal("/v1/me/favorites?ids[songs]=999", Uri.UnescapeDataString(handler.Writes[0].Uri.PathAndQuery));
        Assert.Equal("/v1/me/favorites?ids[songs]=123", Uri.UnescapeDataString(handler.Writes[1].Uri.PathAndQuery));
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.OK, "{\"errors\":[{}]}")]
    public async Task FailedWritesAreNeverReplayed(HttpStatusCode status, string response)
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => Detail(new { name = "Mix", canEdit = true });
        handler.WriteStatus = status;
        handler.WriteResponse = response;
        await Assert.ThrowsAsync<ProviderException>(() =>
            plugin.AddTracksAsync(plugin.State.UserId!, "p.1", [Identity("999")]));
        Assert.Single(handler.Writes);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MultiBatchFailureReportsPartialUpdateAndStopsAtTheFailedBatch()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => """
            {"data":[{"type":"library-playlists","id":"p.1","attributes":{"name":"New","canEdit":true,"trackCount":0}}]}
            """;
        handler.FailWriteNumber = 2;
        var songs = Enumerable.Range(1, 201).Select(i => Identity(i.ToString())).ToArray();
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            plugin.AddTracksAsync(plugin.State.UserId!, "p.1", songs));
        Assert.Contains("part of the update", error.Message);
        Assert.Equal(2, handler.Writes.Count);
        Assert.Equal([Playlists + "/p.1", Playlists + "/p.1/tracks", Playlists + "/p.1/tracks"],
            handler.Paths.Where(path => path.StartsWith(Playlists, StringComparison.Ordinal)));
        await plugin.ShutdownAsync(default);
    }
}
