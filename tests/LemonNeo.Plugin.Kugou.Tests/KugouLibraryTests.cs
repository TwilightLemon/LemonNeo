using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Application.Library;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging.Abstractions;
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
    public async Task HashOnlyRemovalCannotChooseBetweenReleases()
    {
        const string hash = "1234567890abcdef1234567890abcdef";
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => """
                {"data":{"info":[{"listid":2,"list_create_userid":42,"name":"我喜欢","list_ver":17,"count":2}]}}
                """,
            "/v4/get_list_all_file_v3" => $$$"""
                {"data":{"total":2,"list_ver":17,"info":[{"mixsongid":4,"fileid":10,"hash":"{{{hash}}}"},
                    {"mixsongid":5,"fileid":11,"hash":"{{{hash}}}"}]}}
                """,
            _ => throw new InvalidOperationException("No delete should be made.")
        });
        var recording = new ExternalMusicIdentity([new("kugou", hash, "audio-hash")]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.RemoveTracksAsync("42", "cloud:2", [recording]));
    }

    [Fact]
    public async Task PlaylistRemovalChecksAllPagesAndPreservesRecordingIdentity()
    {
        var pages = 0;
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => """
                {"data":{"info":[{"listid":2,"list_create_userid":42,"name":"我喜欢","list_ver":17,"count":2}]}}
                """,
            "/v4/get_list_all_file_v3" when ++pages == 1 => """
                {"data":{"total":2,"list_ver":17,"info":[{"mixsongid":27,"fileid":10,"hash":"1234567890abcdef1234567890abcdef"}]}}
                """,
            "/v4/get_list_all_file_v3" => """{"data":{"total":2,"list_ver":17,"info":[{"mixsongid":4,"fileid":11}]}}""",
            _ => throw new InvalidOperationException()
        });
        var edition = new Track { Title = "Song", Id = new("kugou", "5"), ExternalIds = [new("kugou", "5", "song-id"),
            new("kugou", "1234567890abcdef1234567890abcdef", "audio-hash")] };
        await plugin.RemoveTracksAsync("42", "cloud:2", edition.ExternalIdentities, default);
        Assert.Equal(2, pages);
    }

    [Theory]
    [InlineData("4", """{"fileid":1,"hash":"1234567890abcdef1234567890abcdef"}""")]
    [InlineData("1234567890abcdef1234567890abcdef", """{"fileid":1,"mixsongid":4}""")]
    public async Task IncomparableFavoriteIdsDoNotMeanTheSongWasRemoved(string id, string row)
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list"
            ? """{"data":{"info":[{"listid":2,"list_create_userid":42,"name":"我喜欢","count":1}]}}"""
            : $$$"""{"data":{"total":1,"info":[{{{row}}}]}}""");
        var song = new ExternalMusicIdentity([plugin.GetNativePlaylistId(id)!]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.RemoveTracksAsync("42", "cloud:2", [song], default));
    }

    [Theory]
    [InlineData(0, """{"data":{"info":[]}}""")]
    [InlineData(0, """{"data":{"listid":19,"total":0,"info":[]}}""")]
    [InlineData(1, """{"data":{"total":1,"info":[]}}""")]
    [InlineData(1, """{"data":{"total":1,"list_ver":19,"info":[{"mixsongid":4,"fileid":123}]}}""")]
    [InlineData(2, """{"data":{"total":2,"info":[{"mixsongid":4,"fileid":123}]}}""")]
    public async Task IncompleteOrUnstableFavoritesCannotAuthorizeRemoval(int count, string page)
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list"
            ? $$$"""{"data":{"info":[{"listid":2,"list_create_userid":42,"name":"我喜欢","list_ver":17,"count":{{{count}}}}]}}"""
            : page);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.RemoveTracksAsync("42", "cloud:2",
            [new([new("kugou", "4", "song-id")])], default));
    }

    [Theory]
    [InlineData("4", "songid")]
    [InlineData("1234567890abcdef1234567890abcdef", "hash")]
    public async Task DislikeTargetsOnlyThePersonalRadio(string remoteId, string field)
    {
        Task<string>? payload = null;
        var plugin = await CreateAsync(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v2/personal_recommend", request.RequestUri!.AbsolutePath);
            Assert.Equal("persnfm.service.kugou.com", Assert.Single(request.Headers.GetValues("x-router")));
            Assert.Null(payload);
            payload = request.Content!.ReadAsStringAsync();
            return """{"status":1}""";
        });
        IRadioFeedbackProvider radio = plugin;
        await Assert.ThrowsAsync<ProviderException>(() => radio.DismissRecommendationAsync("99", new("kugou", remoteId), default));
        await Assert.ThrowsAsync<ProviderException>(() => radio.DismissRecommendationAsync("42", new("other", remoteId), default));
        await Assert.ThrowsAsync<ProviderException>(() => radio.DismissRecommendationAsync("42", new("kugou", "invalid"), default));
        Assert.Null(payload);
        await radio.DismissRecommendationAsync("42", new("kugou", remoteId), default);
        using var body = JsonDocument.Parse(await payload!);
        Assert.Equal("garbage", body.RootElement.GetProperty("action").GetString());
        Assert.Equal(42, body.RootElement.GetProperty("userid").GetInt64());
        Assert.Equal(remoteId, body.RootElement.GetProperty(field).GetString());
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task RejectedRadioFeedbackIsNotReplayedAfterRenewal()
    {
        var requests = 0;
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v5/login_by_token")
                return """{"data":{"userid":42,"token":"updated"}}""";
            Assert.Equal("/v2/personal_recommend", request.RequestUri.AbsolutePath);
            requests++;
            return """{"status":0,"error_code":20018}""";
        });
        await Assert.ThrowsAsync<ProviderException>(() => plugin.DismissRecommendationAsync("42", new("kugou", "4"), default));
        Assert.Equal(1, requests);
        Assert.True(plugin.State.IsAuthenticated);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task RejectedHistoryIsNotReplayedAfterRenewal()
    {
        var uploads = 0;
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v5/login_by_token")
                return """{"data":{"userid":42,"token":"updated"}}""";
            Assert.Equal("/playhistory/v1/upload_songs", request.RequestUri.AbsolutePath);
            uploads++;
            return """{"status":0,"error_code":20018}""";
        });
        await Assert.ThrowsAsync<ProviderException>(() => plugin.ReportListeningAsync("42",
            new(new([new("kugou", "4", "song-id")]), TimeSpan.FromSeconds(5), null, false), default));
        Assert.Equal(1, uploads);
        Assert.True(plugin.State.IsAuthenticated);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task UnlikeUsesTheCloudEntryIdAndHistoryUsesOnlyTheRecordingId()
    {
        Task<string>? removal = null, history = null;
        var plugin = await CreateAsync(request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/v7/get_all_list":
                    return """{"data":{"info":[{"listid":2,"list_create_userid":42,"name":"我喜欢","is_def":2,"count":1}]}}""";
                case "/v4/get_list_all_file_v3":
                    return """{"data":{"total":1,"info":[{"mixsongid":4,"fileid":123}]}}""";
                case "/v4/delete_songs":
                    removal = request.Content!.ReadAsStringAsync();
                    return """{"status":1}""";
                case "/playhistory/v1/upload_songs":
                    history = request.Content!.ReadAsStringAsync();
                    return """{"status":1}""";
                default: throw new InvalidOperationException();
            }
        });
        var track = new ExternalMusicIdentity([new("kugou", "4", "song-id")]);
        await plugin.RemoveTracksAsync("42", "cloud:2", [track], default);
        using var delete = JsonDocument.Parse(await removal!);
        Assert.Equal("2", delete.RootElement.GetProperty("listid").GetString());
        Assert.Equal(123, delete.RootElement.GetProperty("data")[0].GetProperty("fileid").GetInt32());
        await plugin.ReportListeningAsync("42", new(new([new("kugou", "4", "song-id")]),
            TimeSpan.FromSeconds(25), null, false), default);
        using var play = JsonDocument.Parse(await history!);
        var song = play.RootElement.GetProperty("songs")[0];
        Assert.Equal(4, song.GetProperty("mxid").GetInt32());
        Assert.Equal(1, song.GetProperty("pc").GetInt32());
    }

    [Fact]
    public async Task AUserPlaylistNamedLikeFavoritesOrADifferentUserCannotAuthorizeAWrite()
    {
        var plugin = await CreateAsync(request =>
        {
            Assert.Equal("/v7/get_all_list", request.RequestUri!.AbsolutePath);
            return """{"data":{"info":[{"listid":13,"list_create_userid":42,"name":"我喜欢","count":0}]}}""";
        });
        var track = new ExternalMusicIdentity([new("kugou", "4", "song-id")]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AddTracksAsync("42", "cloud:13", [track], default));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.RemoveTracksAsync("43", "cloud:13", [track], default));
    }

    [Fact]
    public async Task DiscoveryUsesNativeChartAndPlaylistIdsAndRequiresLogin()
    {
        const string row = """
            {"mixsongid":4,"filename":"Singer - Song.mp3","hash":"1234567890abcdef1234567890abcdef",
             "sizable_cover":"//example.org/{size}/art","timelen":120000}
            """;
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/everyday_song_recommend" or "/v2/personal_recommend" =>
                $$$"""{"data":{"song_list":[{{{row}}}]}}""",
            "/ocean/v6/rank/list" => """{"data":{"info":[{"rankid":22,"rankname":"Chart"}]}}""",
            "/openapi/kmr/v2/rank/audio" => $$$"""{"data":{"songlist":[{{{row}}}]}}""",
            "/v2/special_recommend" => """
                {"data":{"special_list":[{"gid":"collection_3_89_12_0","specialname":"List",
                    "pic":"//example.org/avatar","flexible_cover":"//example.org/{size}/art"}]}}
                """,
            "/musicadservice/container/v1/newsong_publish" => $$"""{"data":[{{row}}]}""",
            "/musicadservice/v1/mobile_newalbum_sp" => """{"data":{"chn":[{"album_id":36,"album_name":"Album"}]}}""",
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        });
        foreach (var kind in new[] { DiscoveryKind.Daily, DiscoveryKind.Radio, DiscoveryKind.NewSongs })
        {
            var track = Assert.Single((await plugin.GetSectionAsync(new(kind))).Tracks);
            Assert.Equal("https://example.org/400/art", track.ArtworkUri?.AbsoluteUri);
        }
        var chart = Assert.Single((await plugin.GetSectionAsync(new(DiscoveryKind.Charts))).Links);
        Assert.Equal("22", chart.Id);
        Assert.Single((await plugin.GetSectionAsync(chart)).Tracks);
        var list = Assert.Single((await plugin.GetSectionAsync(new(DiscoveryKind.Playlists))).Playlists);
        Assert.Equal("public:collection_3_89_12_0", list.Id);
        Assert.Equal("https://example.org/400/art", list.ArtworkUri?.AbsoluteUri);
        Assert.Equal("36", Assert.Single((await plugin.GetSectionAsync(new(DiscoveryKind.NewAlbums))).Albums).Id.RemoteId);
        await plugin.SignOutAsync(default);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetSectionAsync(new(DiscoveryKind.Daily)));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task CollectionsDistinguishOwnedCloudAndFollowedPublicIdentifiers()
    {
        var plugin = await CreateAsync(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v7/get_all_list") return Lists;
            if (request.RequestUri.AbsolutePath == "/openapi/v1/copyright/get_album_goods")
                return """{"data":{"goods":[],"total":0}}""";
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
    public async Task AlbumSubscriptionsAndPurchasesImportByCatalogueId()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => """
                {"data":{"info":[{"source":2,"name":"Saved","listid":92,"list_create_listid":36}]}}
                """,
            "/openapi/v1/copyright/get_album_goods" => """
                {"data":{"total":1,"goods":[{"album_id":37,"album_name":"Bought","cover":"//example.org/{size}/cover"}]}}
                """,
            "/kmr/v2/albums" => """
                {"data":[{"album_id":36,"album_name":"Saved","intro":"Notes"},{"album_id":37,"album_name":"Bought"}]}
                """,
            "/v1/album_audio/lite" => $$$"""{"data":{"total":1,"songs":[{{{Song}}}]}}""",
            _ => throw new InvalidOperationException()
        });
        var lists = new List<RemotePlaylistSummary>();
        await foreach (var list in plugin.GetUserPlaylistsAsync()) lists.Add(list);
        Assert.Equal(["followed-albums:36", "purchased-albums:37"], lists.Select(s => s.Id));
        Assert.Equal("https://example.org/400/cover", lists[1].ArtworkUri?.AbsoluteUri);
        Assert.Null(await plugin.GetPlaylistAsync("purchased-albums:36"));
        foreach (var list in lists)
        {
            var album = await plugin.GetPlaylistAsync(list.Id);
            Assert.True(album!.IsComplete);
            Assert.Equal(list.Name, album.Name);
            Assert.Equal(list.Id.Split(':')[1], Assert.Single(album.Tracks).Album?.Id?.RemoteId);
        }
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PurchaseFailureDoesNotHideCloudListsOrLoseDescriptions()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists.Replace("\"Mine\"", "\"Mine\",\"intro\":\"Notes\""),
            "/openapi/v1/copyright/get_album_goods" => """{"status":0,"error_code":1}""",
            "/v4/get_list_all_file_v3" => $$$"""{"data":{"total":1,"info":[{{{Song}}}]}}""",
            _ => throw new InvalidOperationException()
        });
        var lists = new List<string>();
        await foreach (var list in plugin.GetUserPlaylistsAsync()) lists.Add(list.Id);
        Assert.Contains("cloud:2", lists);
        Assert.Equal("Notes", (await plugin.GetPlaylistAsync("cloud:2"))?.Description);
        await plugin.ShutdownAsync(default);
    }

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
    public async Task MalformedResultsAreNotEmptyAndMissingAlbumPagesCannotBeImported()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v1/search/album" => """{"data":{"lists":[{"AlbumId":"31","AlbumName":"A"}]}}""",
            "/v1/search/author" => """{"data":{"total":2}}""",
            "/v2/search/song" => """{"data":{"total":0}}""",
            "/kmr/v2/albums" => """{"data":[{"album_id":31,"album_name":"A"}]}""",
            "/v1/album_audio/lite" => $$$"""{"data":{"total":2,"songs":[{{{Song}}}]}}""",
            _ => throw new InvalidOperationException()
        });
        Assert.Empty((await plugin.SearchAsync(new("No results"))).Tracks);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.SearchArtistsAsync(new("Invalid")));
        var album = Assert.Single(await plugin.SearchAlbumsAsync(new("A")));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetAlbumAsync(album.Id.RemoteId));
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
    public async Task LikesWithMissingDurationsCanRelinkAddAndRefreshWithoutLosingExistingSongs()
    {
        const int originalCount = 1107;
        var writes = 0;
        var pageReads = 0;
        var plugin = await CreateAsync(request =>
        {
            var count = originalCount + writes;
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/v7/get_all_list":
                    return JsonSerializer.Serialize(new { data = new { info = new[]
                    {
                        new { listid = 2, list_create_userid = 42, name = "我喜欢", is_def = 2, count, list_ver = 7 + writes }
                    } } });
                case "/v4/get_list_all_file_v3":
                    using (var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result))
                    {
                        pageReads++;
                        var page = body.RootElement.GetProperty("page").GetInt32();
                        var size = body.RootElement.GetProperty("pagesize").GetInt32();
                        var offset = (page - 1) * size;
                        var rows = Enumerable.Range(1, count).Skip(offset).Take(size).Select(id => new
                        {
                            fileid = id + 2000, mixsongid = id, hash = id.ToString("x32"),
                            filename = $"Artist - Song {id}", timelen = id <= 10 ? 0 : 120000
                        });
                        return JsonSerializer.Serialize(new { data = new { listid = 2, list_ver = 7 + writes, info = rows } });
                    }
                case "/kmr/v2/audio":
                    return JsonSerializer.Serialize(new { data = new[] { new { mixsongid = originalCount + 1,
                        hash = (originalCount + 1).ToString("x32"), filename = "Artist - Song", timelen = 120000 } } });
                case "/cloudlist.service/v6/add_song":
                    using (var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result))
                    {
                        Assert.Equal("2", body.RootElement.GetProperty("listid").GetString());
                        var song = Assert.Single(body.RootElement.GetProperty("data").EnumerateArray());
                        Assert.Equal(originalCount + 1, song.GetProperty("mixsongid").GetInt32());
                        writes++;
                        return """{"status":1}""";
                    }
                default: throw new InvalidOperationException();
            }
        });
        var library = new LibraryService(new MemoryRepository());
        var playlists = new PlaylistService(library, new FractionalPlaylistOrderingService());
        var registry = new Registry(plugin);
        var folders = new FolderImportService(new HashSet<string>(), playlists, Path.GetTempPath,
            NullLogger<FolderImportService>.Instance);
        var sync = new PlaylistSyncService(library, playlists, new ImportService(registry, playlists), folders, registry);
        Track SongAt(int id) => new()
        {
            Id = new("kugou", id.ToString()), Title = $"Song {id}", Duration = TimeSpan.FromMinutes(2),
            ExternalIds = [new("kugou", id.ToString(), "song-id"), new("kugou", id.ToString("x32"), "audio-hash")]
        };
        // A pre-editing mirror must be upgraded through a complete read before the first write.
        var previous = sync.ImportRemote(new RemotePlaylist
        {
            ProviderId = plugin.Id, Id = "cloud:2", Name = "我喜欢", IsComplete = true, Tracks = [SongAt(1)]
        }, "42");
        var linked = await sync.LinkEditableAsync(plugin.Id, "cloud:2", expectedAccountId: "42");
        Assert.Same(previous, linked);
        Assert.Equal(originalCount, linked.Items.Count);
        Assert.Equal(TimeSpan.FromMinutes(2), linked.Items[0].Track.Duration);
        Assert.Null(linked.Items[1].Track.Duration);
        var editing = new PlaylistEditingService(sync, library, playlists, new PlaylistRecordingResolver());
        var result = await editing.AddTracksAsync(linked.Id, [SongAt(originalCount + 1)]);
        Assert.True(result.LocalRefreshed);
        Assert.Equal(1, result.Modified);
        Assert.Equal(originalCount + 1, linked.Items.Count);
        Assert.Equal(1, writes);
        Assert.Equal(8, pageReads);
        Assert.True(sync.GetMirror(linked.Id)!.IsFavorites);
        Assert.Null(sync.GetMirror(linked.Id)!.LastError);
        await plugin.ShutdownAsync(default);
    }

    private sealed class MemoryRepository : ILibraryRepository
    {
        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MusicLibrary> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new MusicLibrary());
        public Task SaveAsync(LibrarySaveSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    [Theory]
    [InlineData("2", "1", "1234567890abcdef1234567890abcdef", true)]
    [InlineData("2", "1", "", false)]
    [InlineData("2", "0", "1234567890abcdef1234567890abcdef", false)]
    [InlineData("9", "1", "1234567890abcdef1234567890abcdef", false)]
    public async Task OptionalCloudMetadataCannotMaskMissingIdentityOrAnotherList(
        string listId, string songId, string hash, bool complete)
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists,
            "/v4/get_list_all_file_v3" => JsonSerializer.Serialize(new
            {
                data = new { listid = listId, info = new[] { new { mixsongid = songId, hash, filename = "Song" } } }
            }),
            "/kmr/v2/audio" or "/v1/audio/audio" => """{"data":[]}""",
            _ => throw new InvalidOperationException()
        });
        var playlist = await plugin.GetPlaylistAsync("cloud:2");
        Assert.Equal(complete, playlist!.IsComplete);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task CloudMembershipSurvivesOptionalDetailLookupFailure()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists,
            "/v4/get_list_all_file_v3" => """
                {"data":{"info":[{"mixsongid":4,"filename":"Song","hash":"1234567890abcdef1234567890abcdef"}]}}
                """,
            "/kmr/v2/audio" => """{"status":0,"error_code":1}""",
            _ => throw new InvalidOperationException()
        });
        var playlist = await plugin.GetPlaylistAsync("cloud:2");
        Assert.True(playlist!.IsComplete);
        Assert.Null(Assert.Single(playlist.Tracks).Duration);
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
