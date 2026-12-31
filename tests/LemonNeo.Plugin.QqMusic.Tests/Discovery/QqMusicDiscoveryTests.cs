using LemonNeo.Abstractions.Providers;
using Xunit;
using static LemonNeo.Plugin.QqMusic.Tests.QqMusicFixture;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicDiscoveryTests
{
    [Fact]
    public async Task DiscoveryUsesSignedInRpcAndKeepsChartEditionAndPlaylistIds()
    {
        var results = new Queue<string>([
            """{"tracks":[{"mid":"MixSong","name":"Song"}]}""",
            """
            {"modules":[{"grids":[{"id":42,"title":"Daily 30"}]}],
             "grids":[{"id":42,"title":"Duplicate"},{"id":67,"title":"List","picurl":"//y.gtimg.cn/list"}]}
            """,
            """{"group":[{"toplist":[{"topId":3,"title":"Chart","period":"2026-12-27"}]}]}""",
            """{"songInfoList":[{"mid":"TopSong","name":"Song"}]}""",
            """{"songlist":[{"mid":"NewSong","name":"Song"}]}""",
            """{"albums":[{"mid":"AlbumA","name":"Album","singers":[{"mid":"ArtistA","name":"Artist"}]}]}"""
        ]);
        using var http = CreateClient(request =>
        {
            Assert.Equal(Authentication.Cookie, Assert.Single(request.Headers.GetValues("Cookie")));
            if (request.Method == HttpMethod.Get)
            {
                Assert.Contains("disstid=42&", request.RequestUri!.Query);
                return Json("""{"code":0,"cdlist":[{"songlist":[{"mid":"DailySong","name":"Song"}]}]}""");
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            return Json($$$"""{"code":0,"req":{"code":0,"data":{{{results.Dequeue()}}}}}""");
        });
        var api = new QqMusicApiClient(http);
        Task<DiscoveryResult> Get(DiscoverySection section) => api.GetDiscoveryAsync(section, Authentication, default);

        Assert.Equal("MixSong", Assert.Single((await Get(new(DiscoveryKind.Radio))).Tracks).Id.RemoteId);
        Assert.Equal("DailySong", Assert.Single((await Get(new(DiscoveryKind.Daily))).Tracks).Id.RemoteId);
        var lists = (await Get(new(DiscoveryKind.Playlists))).Playlists;
        Assert.Equal("playlist:67", Assert.Single(lists).Id);
        Assert.Equal("https://y.gtimg.cn/list", lists[0].ArtworkUri?.AbsoluteUri);
        var chart = Assert.Single((await Get(new(DiscoveryKind.Charts))).Links);
        Assert.Equal("3:2026-12-27", chart.Id);
        Assert.Equal("TopSong", Assert.Single((await Get(chart)).Tracks).Id.RemoteId);
        Assert.Equal("NewSong", Assert.Single((await Get(new(DiscoveryKind.NewSongs))).Tracks).Id.RemoteId);
        var album = Assert.Single((await Get(new(DiscoveryKind.NewAlbums))).Albums);
        Assert.Equal("Artist", Assert.Single(album.Artists).Name);
        Assert.Empty(results);
    }

    [Fact]
    public async Task DailyAndPlaylistsShareOneGridPerLoginEvenWhenPlaylistsLoadFirst()
    {
        var grids = 0;
        using var http = CreateClient(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Contains("disstid=42&", request.RequestUri!.Query);
                return Json("""{"code":0,"cdlist":[{"songlist":[{"mid":"Daily","name":"Song"}]}]}""");
            }
            grids++;
            return Json("""
                {"code":0,"req":{"code":0,"data":{"grids":[{"id":42},{"id":67,"title":"Playlist"}]}}}
                """);
        });
        var api = new QqMusicApiClient(http);
        var sections = await new QqMusicUserPlugin().GetSectionsAsync();
        Assert.Single(sections, s => s.Kind == DiscoveryKind.Radio);
        Assert.Single(sections, s => s.Kind == DiscoveryKind.Daily);
        var first = await api.GetDiscoveryAsync(new(DiscoveryKind.Playlists), Authentication, default);
        Assert.Equal("playlist:67", Assert.Single(first.Playlists).Id);
        var daily = await api.GetDiscoveryAsync(new(DiscoveryKind.Daily), Authentication, default);
        Assert.Equal("Daily", Assert.Single(daily.Tracks).Id.RemoteId);
        Assert.Equal(1, grids);
        await api.GetDiscoveryAsync(new(DiscoveryKind.Playlists), Authentication, default);
        await api.GetDiscoveryAsync(new(DiscoveryKind.Daily), Authentication with { }, default);
        Assert.Equal(3, grids);
    }

    [Fact]
    public async Task EmptyGridDoesNotRequestADailyPlaylist()
    {
        using var http = CreateClient(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            return Json("""{"code":0,"req":{"code":0,"data":{"grids":[]}}}""");
        });
        var api = new QqMusicApiClient(http);
        Assert.Empty((await api.GetDiscoveryAsync(new(DiscoveryKind.Daily), Authentication, default)).Tracks);
        Assert.Empty((await api.GetDiscoveryAsync(new(DiscoveryKind.Playlists), Authentication, default)).Playlists);
    }
}
