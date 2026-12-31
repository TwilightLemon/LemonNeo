using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;
using static LemonNeo.Plugin.Kugou.Tests.KugouFixture;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouCatalogTests
{
    [Fact]
    public async Task PublicSearchAndDirectLookupReadListInfoCountAndOffsetWithoutLogin()
    {
        const string gid = "collection_3_89_12_0";
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            var uri = request.RequestUri!;
            Assert.DoesNotContain("token=", uri.Query);
            if (uri.AbsolutePath == "/v1/search/special")
                return """{"data":{"lists":[{"specialname":"Public","gid":"collection_3_89_12_0","song_count":2}]}}""";
            Assert.Equal("/pubsongs/v2/get_other_list_file_nofilt", uri.AbsolutePath);
            Assert.Contains("global_collection_id=" + gid, uri.Query);
            var row = uri.Query.Contains("begin_idx=1") ? Song.Replace("Singer", "Second") : Song;
            return $$$"""
                {"data":{"count":2,"list_info":{"global_collection_id":"{{{gid}}}","name":"Public",
                "intro":"Shared","count":2,"list_ver":5},"songs":[{{{row}}}]}}
                """;
        }));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        var hit = Assert.Single(await plugin.SearchPlaylistsAsync(new("Public")));
        Assert.Equal("public:" + gid, hit.Id);
        Assert.Equal(hit, Assert.Single(await plugin.SearchPlaylistsAsync(new(gid))));
        var playlist = await plugin.GetPlaylistAsync(hit.Id);
        Assert.True(playlist!.IsComplete);
        Assert.Equal("Shared", playlist.Description);
        Assert.Equal(["Singer", "Second"], playlist.Tracks.Select(t => t.Artists[0].Name));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PublicSearchEnrichesMissingArtAndRecordingIdsWithoutSendingTheSession()
    {
        var plugin = await CreateAsync(request =>
        {
            Assert.DoesNotContain("token=", request.RequestUri!.Query);
            return request.RequestUri.AbsolutePath switch
            {
                "/v2/search/song" => """{"data":{"lists":[{"MixSongID":4,"SongName":"Title"}]}}""",
                "/kmr/v2/audio" => """
                    {"data":[{"base":{"album_audio_id":4,"songname":"Song","author_name":"Singer"},
                    "album_info":{"cover":"//example.org/{size}/album"},
                    "audio_info":{"timelength":130000,"hash":"1234567890abcdef1234567890abcdef"}}]}
                    """,
                _ => throw new InvalidOperationException()
            };
        });
        var song = Assert.Single((await plugin.SearchAsync(new("Title"))).Tracks);
        Assert.Equal("Title", song.Title);
        Assert.Equal("https://example.org/400/album", song.ArtworkUri?.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(130), song.Duration);
        Assert.Equal(2, song.ExternalIds.Count);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ArtistAndSearchPagesUseTheirOwnOrderingAndOneBasedPaging()
    {
        var plugin = await CreateAsync(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/author/albums"))
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
                var payload = body.RootElement;
                Assert.Equal(2, payload.GetProperty("page").GetInt32());
                Assert.Equal(3, payload.GetProperty("sort").GetInt32());
                Assert.Equal("7", payload.GetProperty("author_id").GetString());
                return """{"total":61,"data":[{"album_id":12,"album_name":"Record","publish_date":"2023-01-24"}]}""";
            }
            Assert.Contains("page=2", uri.Query);
            if (uri.AbsolutePath.EndsWith("/search/author"))
                return """{"data":{"lists":[{"AuthorId":7,"AuthorName":"Singer"}]}}""";
            Assert.Contains("sort=2", uri.Query);
            return """{"data":{"songs":[],"total":50}}""";
        });
        var albums = await plugin.GetArtistAlbumsAsync("7", 2, ArtistSort.Popular);
        Assert.True(albums.HasMore);
        Assert.Equal(new DateOnly(2023, 1, 24), Assert.Single(albums.Albums).ReleaseDate);
        Assert.False((await plugin.GetArtistTracksAsync("7", 2, ArtistSort.Latest, default)).HasMore);
        Assert.Single(await plugin.SearchArtistsAsync(new("Singer") { Page = 2 }));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ArtistTracksUseTheAuthorIdAndPreserveRecordingCredits()
    {
        var plugin = await CreateAsync(request =>
        {
            var uri = request.RequestUri!;
            Assert.Equal("/openapi/kmr/v2/audio_group/author", uri.AbsolutePath);
            Assert.Contains("author_id=843540", uri.Query);
            Assert.Contains("pagesize=50", uri.Query);
            Assert.DoesNotContain("token=", uri.Query);
            return """
                {"data":{"total":51,"songs":[{"audio_name":"First - Second","album_audio_id":7,"audio_id":8,
                "authors":[{"base":{"author_id":843540,"author_name":"milet"}},{"base":{"author_id":9,"author_name":"Guest"}}],
                "album_id":10,"album_info":{"album_name":"Album","cover":"//example.org/{size}/a.jpg"},
                "audio_info":{"hash":"1234567890abcdef1234567890abcdef","timelength":125000}}]}}
                """;
        });
        var first = await plugin.GetArtistTracksAsync("843540", 1);
        Assert.Equal(51, first.TotalCount);
        Assert.True(first.HasMore);
        var track = Assert.Single(first.Tracks);
        Assert.Equal("First - Second", track.Title);
        Assert.Equal("7", track.Id.RemoteId);
        Assert.Equal(["843540", "9"], track.Artists.Select(a => a.Id?.RemoteId));
        Assert.Equal("10", track.Album?.Id?.RemoteId);
        Assert.Equal(TimeSpan.FromSeconds(125), track.Duration);
        Assert.Equal(2, track.ExternalIds.Count);
        Assert.False((await plugin.GetArtistTracksAsync("843540", 2)).HasMore);
        Assert.Empty((await plugin.GetArtistTracksAsync("invalid", 1)).Tracks);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MissingArtistSongsFailUnlessTheServiceConfirmsAnEmptyList()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.Query.Contains("author_id=1")
            ? """{"data":{"total":0}}""" : """{"data":{"total":5}}""");
        Assert.Empty((await plugin.GetArtistTracksAsync("1", 1)).Tracks);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetArtistTracksAsync("2", 1));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task SearchRetriesTransientGatewayFailureOnceAndKeepsResultsWithoutArtwork()
    {
        var handler = new SearchHandler();
        var plugin = new KugouUserPlugin(handler);
        await plugin.InitializeAsync(new TestPluginContext(), default);
        Assert.Single((await plugin.SearchAsync(new("Song"))).Tracks);
        Assert.Equal(2, handler.SearchCalls);
        await plugin.ShutdownAsync(default);
    }

    private sealed class SearchHandler : HttpMessageHandler
    {
        public int SearchCalls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/v2/search/song" && ++SearchCalls == 2)
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = new StringContent($$$"""{"data":{"lists":[{{{Song}}}]}}""")
                });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway));
        }
    }

    [Fact]
    public async Task SearchProducesCatalogueAndLyricIdentitiesAndHonorsNamespace()
    {
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            Assert.DoesNotContain("token=", request.RequestUri!.Query);
            return """
                {"data":{"lists":[{"SongName":"Live","MixSongID":321,"Audioid":90,
                    "FileHash":"ABCDEF1234567890ABCDEF1234567890","Duration":125,
                    "SingerName":"A、B","SingerId":[8,9],"AlbumName":"Album","AlbumID":"12",
                    "Image":"http://imge.kugou.com/{size}/a.jpg"}]}}
                """;
        }));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        Assert.Empty((await plugin.SearchAsync(new SearchRequest("Live", SourceNamespace: "qqmusic"))).Tracks);
        var track = Assert.Single((await plugin.SearchAsync(new SearchRequest("Live"))).Tracks);
        Assert.Equal(new MusicItemId("kugou", "321"), track.Id);
        Assert.Equal(["8", "9"], track.Artists.Select(artist => artist.Id?.RemoteId));
        Assert.Equal("12", track.Album?.Id?.RemoteId);
        Assert.Equal(TimeSpan.FromSeconds(125), track.Duration);
        Assert.Equal("https://imge.kugou.com/400/a.jpg", track.ArtworkUri?.AbsoluteUri);
        Assert.Contains(new ExternalMusicId("kugou", "321", "song-id"), track.ExternalIds);
        Assert.Contains(new ExternalMusicId("kugou", "abcdef1234567890abcdef1234567890", "audio-hash"), track.ExternalIds);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ExactLookupRejectsAnotherRecording()
    {
        var plugin = await CreateAsync(_ => $$$"""{"data":[{{{Song}}}]}""");
        Assert.Null(await plugin.GetTrackAsync("12"));
        Assert.Null(await plugin.GetTrackAsync("bad-id"));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MetadataMatchingPreservesOriginalIdentityAndAddsBothKugouIds()
    {
        var plugin = new KugouUserPlugin(new TestHandler(_ => $$$"""{"data":{"lists":[{{{Song}}}]}}"""));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        var registry = new Registry(plugin);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        var local = new Track
        {
            Id = new MusicItemId("local", "recording"), Title = "Song",
            Artists = [new ArtistRef { Name = "Singer" }], Duration = TimeSpan.FromMinutes(2)
        };
        var lookup = await metadata.LookupMissingAsync(local, ["kugou"]);
        var matched = MetadataService.AddSelectedIdentities(local, [lookup.Matches[0]]);
        Assert.Equal(local.Id, matched.Id);
        Assert.Equal(["song-id", "audio-hash"], matched.ExternalIds.Select(id => id.Kind));
        Assert.Empty((await metadata.LookupMissingAsync(matched, ["kugou"])).Matches);
        await plugin.ShutdownAsync(default);
    }
}
