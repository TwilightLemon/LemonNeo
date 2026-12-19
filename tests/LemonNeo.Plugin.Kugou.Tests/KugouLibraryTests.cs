using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouLibraryTests
{
    private const string Profile = """{"data":{"userid":42}}""";
    private const string Song = """
        {"mixsongid":4,"filename":"Singer - Song.mp3","hash":"1234567890abcdef1234567890abcdef","timelen":120000}
        """;
    private const string Lists = """
        {"data":{"info":[
            {"listid":1,"list_create_userid":42,"name":"Liked","is_def":1,"count":2},
            {"listid":2,"list_create_userid":42,"name":"Mine","song_count":1},
            {"listid":3,"list_create_userid":89,"list_create_gid":"collection_3_89_12_0","name":"Other"},
            {"listid":4,"source":2,"list_create_userid":89,"name":"Album"}
        ]}}
        """;

    private static async Task<KugouUserPlugin> CreateAsync(Func<HttpRequestMessage, string> respond)
    {
        var plugin = new KugouUserPlugin(new TestHandler(request =>
            request.RequestUri!.AbsolutePath == "/v3/get_my_info" ? Profile : respond(request)));
        await plugin.InitializeAsync(KugouAuthenticationTests.SignedIn(), default);
        return plugin;
    }

    [Fact]
    public async Task CollectionsDistinguishOwnedCloudAndFollowedPublicIdentifiers()
    {
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v7/get_all_list") return Lists;
            Assert.Equal("/pubsongs/v2/get_other_list_file_nofilt", request.RequestUri.AbsolutePath);
            Assert.Contains("global_collection_id=collection_3_89_12_0", request.RequestUri.Query);
            return $$$"""{"data":{"total":1,"info":[{{{Song}}}]}}""";
        });
        var groups = new List<RemotePlaylistCollection>();
        await foreach (var group in plugin.GetUserPlaylistCollectionsAsync()) groups.Add(group);
        Assert.Equal(["liked", "created", "followed"], groups.Select(group => group.Id));
        Assert.Equal(["cloud:1", "cloud:2", "public:collection_3_89_12_0"],
            groups.SelectMany(group => group.Playlists).Select(list => list.Id));
        var playlist = await plugin.GetPlaylistAsync(groups[2].Playlists[0].Id);
        Assert.True(playlist!.IsComplete);
        Assert.Null(await plugin.GetPlaylistAsync("cloud:3"));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MultiplePagesPreserveDuplicateRecordingsAndOrder()
    {
        var calls = 0;
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v7/get_all_list") return Lists;
            Assert.Equal("/v4/get_list_all_file_v3", request.RequestUri.AbsolutePath);
            var row = Song.Replace("{", $"{{\"fileid\":{++calls},");
            return $$$"""{"data":{"total":2,"info":[{{{row}}}]}}""";
        });
        var playlist = await plugin.GetPlaylistAsync("cloud:1");
        Assert.True(playlist!.IsComplete);
        Assert.Equal(2, calls);
        Assert.Equal(["4", "4"], playlist.Tracks.Select(track => track.Id.RemoteId));
        Assert.All(playlist.Tracks, track =>
        {
            Assert.Equal("Song", track.Title);
            Assert.Equal("Singer", Assert.Single(track.Artists).Name);
            Assert.Equal(TimeSpan.FromMinutes(2), track.Duration);
        });
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("""{"data":{"info":[]}}""", false)]
    [InlineData("""{"data":{"info":[],"total":0}}""", true)]
    [InlineData("""{"data":{"info":[],"total":3}}""", false)]
    [InlineData("""{"data":{"info":[{}],"total":1}}""", false)]
    public async Task OnlyConfirmedCompleteSnapshotsCanBeSynchronized(string response, bool expected)
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list" ? Lists : response);
        var playlist = await plugin.GetPlaylistAsync("public:collection_3_89_12_0");
        Assert.Equal(expected, playlist!.IsComplete);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task LargePlaylistRequiresBothPagesAndAStableVersion()
    {
        var trackPages = 0;
        var listReads = 0;
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v7/get_all_list")
            {
                listReads++;
                return """{"data":{"info":[{"listid":1,"list_create_userid":42,"name":"Large","song_count":301,"list_ver":1}]}}""";
            }
            var page = ++trackPages;
            var rows = Enumerable.Range(page == 1 ? 1 : 301, page == 1 ? 300 : 1)
                .Select(i => Song.Replace("{", $"{{\"fileid\":{i},").Replace("Singer - Song", $"Singer - {i}"));
            return "{\"data\":{\"total\":301,\"info\":[" + string.Join(',', rows) + "]}}";
        });
        var list = await plugin.GetPlaylistAsync("cloud:1");
        Assert.True(list!.IsComplete);
        Assert.Equal(301, list.Tracks.Count);
        Assert.Equal("301", list.Tracks[^1].Title);
        Assert.Equal(2, trackPages);
        Assert.Equal(2, listReads);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task RepeatingLastPageIsNotACompleteSnapshot()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list"
            ? Lists : $$$"""{"data":{"total":2,"info":[{{{Song}}}]}}""");
        var list = await plugin.GetPlaylistAsync("cloud:1");
        Assert.False(list!.IsComplete);
        Assert.Single(list.Tracks);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MissingPagesAndConflictingCountsCannotOverwriteExistingTracks()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list"
            ? Lists : $$$"""{"data":{"total":1,"info":[{{{Song}}}]}}""");
        var list = await plugin.GetPlaylistAsync("cloud:1");
        Assert.False(list!.IsComplete);
        Assert.Single(list.Tracks);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task BatchLookupDoesNotDependOnResponseOrder()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists,
            "/v4/get_list_all_file_v3" => """{"data":{"info":[{"mixsongid":2},{"mixsongid":1}]}}""",
            "/kmr/v2/audio" => """
                {"data":[
                {"base":{"album_audio_id":1,"songname":"One","author_name":"A"},
                 "audio_info":{"hash":"1234567890abcdef1234567890abcdef","duration":120000}},
                {"base":{"album_audio_id":2,"songname":"Two","author_name":"B"},
                 "audio_info":{"hash":"abcdef1234567890abcdef1234567890","duration":100000}}]}
                """,
            _ => throw new InvalidOperationException()
        });
        var list = await plugin.GetPlaylistAsync("cloud:1");
        Assert.True(list!.IsComplete);
        Assert.Equal(["Two", "One"], list.Tracks.Select(track => track.Title));
        await plugin.ShutdownAsync(default);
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

    private sealed class Registry(IMusicProvider provider) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers { get; } = [provider];
        public IMusicProvider? Get(string id) => id == provider.Id ? provider : null;
    }

    [Fact]
    public async Task MissingResponseDoesNotMeanEmptyPlaylist()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list" ? Lists : "{}");
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetPlaylistAsync("cloud:1"));
        await plugin.ShutdownAsync(default);
    }
}
