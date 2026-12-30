using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicApiClientTests
{
    private static readonly QqMusicCredentials Authentication = new("test-cookie", "1234", 5381, "0123456789");

    private const string Favorites = """{"code":0,"req":{"code":0,"data":{"v_playlist":[{"tid":718,"dirId":201,"dirName":"我喜欢"}]}}}""";
    private const string Detail = """{"code":0,"req":{"code":0,"data":{"track_info":{"mid":"SongMid","id":377,"type":7}}}}""";
    // Deliberately stale cached Gtk and distinct tickets.
    private static readonly QqMusicCredentials MusicSession = new(
        "tmeLoginType=2; musickey=rpc-test; qqmusic_key=rpc-test; qm_keyst=web-test; uin=1234", "1234", 5381, "0123456789");
    private static readonly ExternalMusicIdentity FavoriteSong = new(
        [new("qqmusic", "SongMid", "song-mid"), new("qqmusic", "377", "song-id")]);

    [Fact]
    public async Task ArtistAlbumOrderAndDiscoveryOffsetsUseTheirOwnRpcParameters()
    {
        using var http = CreateClient(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
                var parameters = body.RootElement.GetProperty("req").GetProperty("param");
                Assert.Equal(30, parameters.GetProperty("sin").GetInt32());
                return Json("""{"req":{"code":0,"data":{"total":70,"albums":[{"mid":"abc","name":"Title"}]}}}""");
            }
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            using var payload = JsonDocument.Parse(query.Split("data=")[1]);
            var rpc = payload.RootElement.GetProperty("req");
            Assert.Equal("GetAlbumList", rpc.GetProperty("method").GetString());
            var args = rpc.GetProperty("param");
            Assert.Equal(30, args.GetProperty("begin").GetInt32());
            Assert.Equal(0, args.GetProperty("order").GetInt32());
            return Json("""
                {"req":{"code":0,"data":{"total":31,"albumList":[
                {"albumMid":"abc","albumName":"Title","publishDate":"2023-07-05"}]}}}
                """);
        });
        var api = new QqMusicApiClient(http);
        var albums = await api.GetArtistAlbumsAsync("Singer", 2, ArtistSort.Latest, default);
        Assert.False(albums.HasMore);
        Assert.Equal(new DateOnly(2023, 7, 5), Assert.Single(albums.Albums).ReleaseDate);
        var section = await api.GetDiscoveryAsync(new(DiscoveryKind.NewAlbums) { Page = 2 }, Authentication, default);
        Assert.True(section.HasMore);
    }

    [Fact]
    public async Task ArtistTracksUseSingerMidAndZeroBasedOffset()
    {
        using var http = CreateClient(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            using var payload = JsonDocument.Parse(query.Split("data=")[1]);
            var rpc = payload.RootElement.GetProperty("req");
            Assert.Equal("music.musichallSong.SongListInter", rpc.GetProperty("module").GetString());
            Assert.Equal("GetSingerSongList", rpc.GetProperty("method").GetString());
            var args = rpc.GetProperty("param");
            Assert.Equal("SingerA", args.GetProperty("singerMid").GetString());
            Assert.Equal(50, args.GetProperty("num").GetInt32());
            Assert.Equal(50, args.GetProperty("begin").GetInt32());
            return Json("""
                {"code":0,"req":{"code":0,"data":{"singerMid":"SingerA","totalNum":51,
                "songList":[{"songInfo":{"mid":"M","id":12,"name":"Song","interval":120,
                "singer":[{"mid":"SingerA","name":"A"},{"mid":"SingerB","name":"B"}]}}]}}}
                """);
        });
        var api = new QqMusicApiClient(http);
        var page = await api.GetArtistTracksAsync("SingerA", 2, default);
        Assert.False(page.HasMore);
        Assert.Equal(51, page.TotalCount);
        var song = Assert.Single(page.Tracks);
        Assert.Equal(new MusicItemId("qqmusic", "M"), song.Id);
        Assert.Equal(["SingerA", "SingerB"], song.Artists.Select(a => a.Id?.RemoteId));
        Assert.Equal(2, song.ExternalIds.Count);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.GetArtistTracksAsync("SingerA", 0, default));
    }

    [Theory]
    [InlineData("""{"totalNum":5}""")]
    [InlineData("""{"totalNum":5,"songList":[{}]}""")]
    [InlineData("""{"singerMid":"Another","totalNum":0}""")]
    public async Task InvalidArtistPagesDoNotLookEmpty(string data)
    {
        using var http = CreateClient(_ => Json($$$"""{"req":{"code":0,"data":{{{data}}}}}"""));
        await Assert.ThrowsAsync<ProviderException>(() =>
            new QqMusicApiClient(http).GetArtistTracksAsync("SingerA", 1, default));
    }

    [Theory]
    [InlineData(true, "AddSonglist")]
    [InlineData(false, "DelSonglist")]
    public async Task FavoritesVerifyPersonalTidAndWriteTheVerifiedSongOnce(bool add, string method)
    {
        var writes = 0;
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            if (body.Contains("GetPlaylistByUin")) return Json(Favorites);
            if (body.Contains("get_song_detail_yqq"))
            {
                Assert.Contains("\"song_mid\":\"SongMid\"", body);
                return Json(Detail);
            }
            writes++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(QqMusicApiClient.RpcUri, request.RequestUri);
            Assert.Equal("uin=1234; qqmusic_uin=1234; qqmusic_key=rpc-test; qm_keyst=rpc-test; tmeLoginType=2",
                Assert.Single(request.Headers.GetValues("Cookie")));
            Assert.Equal("application/json", request.Content.Headers.ContentType?.MediaType);
            Assert.Equal("QQMusic 14090008(android 10)", request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Referrer);
            Assert.False(request.Headers.Contains("Origin"));
            using var payload = JsonDocument.Parse(body);
            var comm = payload.RootElement.GetProperty("comm");
            Assert.Equal("1234", comm.GetProperty("qq").GetString());
            Assert.Equal("rpc-test", comm.GetProperty("authst").GetString());
            Assert.Equal("2", comm.GetProperty("tmeLoginType").GetString());
            Assert.Equal("qqmusic", comm.GetProperty("tmeAppID").GetString());
            Assert.Equal("10003505", comm.GetProperty("chid").GetString());
            Assert.Equal(11, comm.GetProperty("ct").GetInt32());
            Assert.Equal(14090008, comm.GetProperty("cv").GetInt32());
            Assert.Equal(14090008, comm.GetProperty("v").GetInt32());
            Assert.False(comm.TryGetProperty("g_tk", out _));
            Assert.False(comm.TryGetProperty("uin", out _));
            var rpc = payload.RootElement.GetProperty("req_0");
            Assert.Equal("music.musicasset.PlaylistDetailWrite", rpc.GetProperty("module").GetString());
            Assert.Equal(method, rpc.GetProperty("method").GetString());
            var param = rpc.GetProperty("param");
            Assert.Equal(201, param.GetProperty("dirId").GetInt32());
            Assert.True(param.GetProperty("bFmtUtf8").GetBoolean());
            Assert.Equal(718, param.GetProperty("tid").GetInt64());
            Assert.Equal("我喜欢", param.GetProperty("dirName").GetString());
            var song = Assert.Single(param.GetProperty("v_songInfo").EnumerateArray());
            Assert.Equal(377, song.GetProperty("songId").GetInt32());
            Assert.Equal(7, song.GetProperty("songType").GetInt32());
            return Json("""{"code":0,"req_0":{"code":0,"data":{"retCode":0}}}""");
        });
        await new QqMusicApiClient(http).ChangePlaylistTracksAsync(MusicSession, "playlist:718", [FavoriteSong], add, default);
        Assert.Equal(1, writes);
    }

    [Fact]
    public void LoginSignatureMatchesPublishedQmwebFixture()
    {
        Assert.Equal("zzcfb3415bc4nfoxmd9uik71mkomtubjfjp141a1cbbcc", QqMusicWebProtocol.Sign("hello world"u8));
    }

    [Theory]
    [InlineData(2, "QQConnectLogin.LoginServer", "QQLogin")]
    [InlineData(1, "music.login.LoginServer", "Login")]
    public async Task LoginAndRefreshKeepMobileContextWithoutSendingBrowserCookies(int type, string module, string method)
    {
        string? uid = null;
        var requests = 0;
        using var http = CreateClient(request =>
        {
            var refreshing = requests++ != 0;
            var bytes = request.Content!.ReadAsByteArrayAsync().Result;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://u.y.qq.com/cgi-bin/musics.fcg", request.RequestUri!.GetLeftPart(UriPartial.Path));
            Assert.EndsWith("&sign=" + QqMusicWebProtocol.Sign(bytes), request.RequestUri.Query);
            Assert.Equal("application/json", request.Content.Headers.ContentType?.MediaType);
            Assert.Equal("https://y.qq.com/", request.Headers.Referrer?.AbsoluteUri);
            using var doc = JsonDocument.Parse(bytes);
            var comm = doc.RootElement.GetProperty("comm");
            Assert.Equal(11, comm.GetProperty("ct").GetInt32());
            Assert.Equal(13020508, comm.GetProperty("cv").GetInt32());
            Assert.Equal(13020508, comm.GetProperty("v").GetInt32());
            Assert.Equal(type.ToString(), comm.GetProperty("tmeLoginType").GetString());
            var rpc = doc.RootElement.GetProperty("req_0");
            Assert.Equal(refreshing ? "music.login.LoginServer" : module, rpc.GetProperty("module").GetString());
            Assert.Equal(refreshing ? "Login" : method, rpc.GetProperty("method").GetString());
            if (!refreshing)
            {
                Assert.False(request.Headers.Contains("Cookie"));
                Assert.False(comm.TryGetProperty("authst", out _));
                Assert.Equal("one-time", rpc.GetProperty("param").GetProperty("code").GetString());
                uid = comm.GetProperty("uid").GetString();
                Assert.Equal("0123456789", uid);
                var response = Json("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234,"musickey":"rpc","refresh_key":"refresh"}}}""");
                response.Headers.TryAddWithoutValidation("Set-Cookie", "qm_keyst=web; Domain=y.qq.com; Path=/; Secure");
                return response;
            }
            Assert.Equal(uid, comm.GetProperty("uid").GetString());
            Assert.Equal("1234", comm.GetProperty("qq").GetString());
            Assert.Equal("rpc", comm.GetProperty("authst").GetString());
            var cookie = Assert.Single(request.Headers.GetValues("Cookie"));
            Assert.Equal(type == 1, cookie.Contains("wxuin=1234"));
            Assert.DoesNotContain("refresh", cookie);
            Assert.Contains("qm_keyst=rpc", cookie);
            Assert.Equal("refresh", rpc.GetProperty("param").GetProperty("refresh_key").GetString());
            return Json("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234,"musickey":"rotated"}}}""");
        });
        var api = new QqMusicApiClient(http);
        var first = await api.MobileLoginAsync(type, new { code = "one-time" }, "0123456789", default);
        Assert.Equal(uid, first.MobileUid);
        Assert.Contains("qm_keyst=web", first.Cookie);
        Assert.Contains("qm_refresh_key=refresh", first.Cookie);
        var restored = JsonSerializer.Deserialize<QqMusicCredentials>(JsonSerializer.Serialize(first))!;
        var updated = await api.MobileLoginAsync(type, new { refresh_key = "refresh" }, restored.MobileUid, default, restored);
        Assert.Equal(uid, updated.MobileUid);
        Assert.Equal("rotated", QqMusicUserPlugin.MobileLogin(updated).Key);
        Assert.DoesNotContain("qm_keyst=web", updated.Cookie);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData("""{"code":0,"req_0":{"code":80105,"data":{"musicid":1234,"musickey":"bad"}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"musickey":"missing-user"}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234}}}""")]
    [InlineData("invalid")]
    public async Task InvalidLoginCannotReuseAnAuthorizationCode(string response)
    {
        var count = 0;
        using var http = CreateClient(_ => { count++; return Json(response); });
        await Assert.ThrowsAsync<ProviderException>(() =>
            new QqMusicApiClient(http).MobileLoginAsync(2, new { code = "one-time" }, "0123456789", default));
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("""{"code":80105}""")]
    [InlineData("""{"code":0,"req_0":{"code":80105,"data":{"retCode":0}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"retCode":4}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"retCode":80105,"data":{"retCode":0}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"code":80105,"retCode":0}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"subcode":1,"retCode":0}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{}}}""")]
    [InlineData("invalid")]
    public async Task FavoriteFailureIsNeverReplayedOrReportedAsSuccess(string response)
    {
        var writes = 0;
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            if (body.Contains("GetPlaylistByUin")) return Json(Favorites);
            if (body.Contains("get_song_detail_yqq")) return Json(Detail);
            writes++;
            return Json(response);
        });
        var error = await Assert.ThrowsAsync<ProviderException>(() => new QqMusicApiClient(http)
            .ChangePlaylistTracksAsync(MusicSession, "playlist:718", [FavoriteSong], true, default));
        Assert.Equal(1, writes);
        if (response.Contains("80105")) Assert.Contains("80105", error.Message);
    }

    [Theory]
    [InlineData(true, "AddSonglist")]
    [InlineData(false, "DelSonglist")]
    public async Task RejectedFavoriteReportsOnlyTheOriginalError(bool add, string method)
    {
        var requests = 0;
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            requests++;
            if (body.Contains("GetPlaylistByUin")) return Json(Favorites);
            if (body.Contains("get_song_detail_yqq")) return Json(Detail);
            Assert.Contains(method, body);
            return Json("""{"code":0,"req_0":{"code":80105,"data":{"retCode":0}}}""");
        });
        var error = await Assert.ThrowsAsync<ProviderException>(() => new QqMusicApiClient(http)
            .ChangePlaylistTracksAsync(MusicSession, "playlist:718", [FavoriteSong], add, default));
        Assert.Equal($"QQ Music {method} API returned code 80105.", error.Message);
        Assert.Equal(3, requests);
    }

    [Fact]
    public async Task UncertainFavoriteWriteDoesNotRetry()
    {
        var writes = 0;
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            if (body.Contains("GetPlaylistByUin")) return Json(Favorites);
            if (body.Contains("get_song_detail_yqq")) return Json(Detail);
            writes++;
            throw new HttpRequestException("Connection interrupted.");
        });
        await Assert.ThrowsAsync<HttpRequestException>(() => new QqMusicApiClient(http)
            .ChangePlaylistTracksAsync(MusicSession, "playlist:718", [FavoriteSong], true, default));
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData("playlist:719", "SongMid", 377)]
    [InlineData("playlist:718", "SongMid", 378)]
    [InlineData("playlist:718", "OtherMid", 377)]
    public async Task MismatchedPlaylistOrRecordingCannotChangeFavorites(string playlist, string mid, int id)
    {
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            if (body.Contains("GetPlaylistByUin")) return Json(Favorites);
            Assert.Contains("get_song_detail_yqq", body);
            return Json(JsonSerializer.Serialize(new { code = 0, req = new { code = 0,
                data = new { track_info = new { id, mid, type = 0 } } } }));
        });
        await Assert.ThrowsAsync<ProviderException>(() => new QqMusicApiClient(http)
            .ChangePlaylistTracksAsync(MusicSession, playlist, [FavoriteSong], true, default));
    }

    [Fact]
    public async Task ListeningReportsActualDurationAndRejectsNegativeAcknowledgement()
    {
        Task<byte[]>? payload = null;
        using var http = CreateClient(request =>
        {
            Assert.Equal("stat6.y.qq.com", request.RequestUri!.Host);
            payload = request.Content!.ReadAsByteArrayAsync();
            return Json("""{"code":5}""");
        });
        var api = new QqMusicApiClient(http);
        var record = new ListeningRecord(new([new("qqmusic", "377", "song-id")]),
            TimeSpan.FromSeconds(32.5), TimeSpan.FromSeconds(205), false);
        await Assert.ThrowsAsync<ProviderException>(() =>
            api.SendListeningAsync(new("qm_keyst=test; musickey=test; tmeLoginType=2", "1234", 5381, "0123456789"), record, default));
        using var content = new GZipStream(new MemoryStream(await payload!), CompressionMode.Decompress);
        var item = XElement.Load(content).Element("item")!;
        Assert.Equal("377", item.Attribute("songid")?.Value);
        Assert.Equal("32", item.Attribute("time")?.Value);
        Assert.Equal("32500", item.Attribute("play_duration_mi")?.Value);
        Assert.Equal("205000", item.Attribute("audiotime")?.Value);
    }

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

    [Fact]
    public async Task ReadsAccountDetailsFromProfile()
    {
        using var http = CreateClient(_ => Json("""
            {"code":0,"data":{"creator":{"nick":"Test user","headpic":"//y.gtimg.cn/avatar.jpg"}}}
            """));
        var profile = await new QqMusicApiClient(http).GetProfileAsync(Authentication, default);
        Assert.Equal("1234", profile.UserId);
        Assert.Equal("Test user", profile.Nickname);
        Assert.Equal("https://y.gtimg.cn/avatar.jpg", profile.AvatarUri?.AbsoluteUri);
    }

    [Fact]
    public async Task ReadsFollowedPlaylistCover()
    {
        using var http = CreateClient(_ => Json("""
            {"code":0,"data":{"cdlist":[{"dissid":200,"dissname":"Followed","songnum":12,"logo":"//y.gtimg.cn/followed.jpg"}]}}
            """));

        var playlists = await new QqMusicApiClient(http).GetFollowedPlaylistsAsync(Authentication, default);

        var playlist = Assert.Single(playlists);
        Assert.Equal(12, playlist.TrackCount);
        Assert.Equal("https://y.gtimg.cn/followed.jpg", playlist.ArtworkUri?.AbsoluteUri);
    }

    [Fact]
    public async Task ListsFollowedAlbumsUsingAccountParametersAndNativeMetadata()
    {
        using var http = CreateClient(request =>
        {
            Assert.Equal("c.y.qq.com", request.RequestUri!.Host);
            Assert.Contains("reqtype=2", request.RequestUri.Query);
            Assert.Contains("userid=1234", request.RequestUri.Query);
            Assert.Contains("loginUin=1234", request.RequestUri.Query);
            Assert.Contains("g_tk=5381", request.RequestUri.Query);
            Assert.Contains("sin=0&ein=89", request.RequestUri.Query);
            Assert.Equal(Authentication.Cookie, Assert.Single(request.Headers.GetValues("Cookie")));
            return Json("""
                {"code":0,"data":{"has_more":0,"albumlist":[
                  {"albummid":"AlbumA","albumname":"Followed","songnum":"14","pic":"//y.gtimg.cn/album.jpg"},
                  {"albummid":"AlbumB","albumname":"No count"},
                  {"albummid":"AlbumA","albumname":"Duplicate"},
                  {"albumname":"No identifier"}
                ]}}
                """);
        });

        var albums = await new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default);

        Assert.Equal(["album:AlbumA", "album:AlbumB"], albums.Select(a => a.Id));
        Assert.Equal(["Followed", "No count"], albums.Select(a => a.Name));
        Assert.Equal([14, null], albums.Select(a => a.TrackCount));
        Assert.Equal("https://y.gtimg.cn/album.jpg", albums[0].ArtworkUri?.AbsoluteUri);
        Assert.EndsWith("T002R500x500M000AlbumB.jpg", albums[1].ArtworkUri?.AbsoluteUri);
    }

    [Fact]
    public async Task PaginatesFollowedAlbumsAndDeduplicatesAcrossPages()
    {
        var requests = 0;
        using var http = CreateClient(request =>
        {
            requests++;
            if (requests == 1)
            {
                Assert.Contains("sin=0&ein=89", request.RequestUri!.Query);
                return AlbumPage(Enumerable.Range(0, 90), hasMore: 1);
            }

            Assert.Contains("sin=90&ein=179", request.RequestUri!.Query);
            return AlbumPage([89, 90, 91], hasMore: 0);
        });

        var albums = await new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default);

        Assert.Equal(2, requests);
        Assert.Equal(92, albums.Count);
        Assert.Equal(Enumerable.Range(0, 92).Select(id => $"album:Album{id}"), albums.Select(a => a.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopsOnLastOrRepeatedFullPage(bool repeatPage)
    {
        var requests = 0;
        using var http = CreateClient(_ =>
        {
            requests++;
            Assert.True(requests <= 2, "Pagination should stop when the server repeats a page.");
            return AlbumPage(Enumerable.Range(0, 90), hasMore: repeatPage ? 1 : 0);
        });

        var albums = await new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default);

        Assert.Equal(repeatPage ? 2 : 1, requests);
        Assert.Equal(90, albums.Count);
    }

    [Theory]
    [InlineData("{\"code\":0,\"data\":{\"albumlist\":[]}}")]
    [InlineData("{\"code\":0,\"data\":{}}")]
    public async Task HandlesEmptyFollowedAlbums(string json)
    {
        using var http = CreateClient(_ => Json(json));
        Assert.Empty(await new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default));
    }

    [Fact]
    public async Task ReportsFollowedAlbumApiFailure()
    {
        using var http = CreateClient(_ => Json("""{"code":500}"""));
        await Assert.ThrowsAsync<ProviderException>(() =>
            new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default));
    }

    [Fact]
    public async Task ReportsExpiredSessionWhenListingFollowedAlbums()
    {
        using var http = CreateClient(_ => Json("""{"code":1000}"""));
        await Assert.ThrowsAsync<QqSessionExpiredException>(() =>
            new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, default));
    }

    [Fact]
    public async Task KeepsPurchasedCountUnknownWithoutFetchingAlbumDetails()
    {
        var requests = 0;
        using var http = CreateClient(_ =>
        {
            requests++;
            return Json("""
                {"code":0,"data":{"albumlist":[
                  {"albummid":"AlbumA","album_name":"Purchased"},
                  {"albummid":"AlbumB","album_name":"Known","song_cnt":"12"}
                ]}}
                """);
        });

        var albums = await new QqMusicApiClient(http).GetPurchasedAlbumsAsync(Authentication, default);

        Assert.Equal(1, requests);
        Assert.Equal([null, 12], albums.Select(a => a.TrackCount));
        Assert.All(albums, album => Assert.NotNull(album.ArtworkUri));
        Assert.EndsWith("T002R500x500M000AlbumA.jpg", albums[0].ArtworkUri?.AbsoluteUri);
    }

    [Fact]
    public async Task ImportsFollowedAlbumThroughExistingAlbumDetailEndpoint()
    {
        using var http = CreateClient(request =>
        {
            Assert.Contains("albummid=AlbumA", request.RequestUri!.Query);
            Assert.Contains("song_num=999", request.RequestUri.Query);
            return Json("""{"code":0,"data":{"name":"Album","list":[{"songmid":"TrackA","songname":"Track"}]}}""");
        });

        var album = await new QqMusicApiClient(http).GetAlbumAsync(Authentication, "AlbumA", default);

        Assert.NotNull(album);
        Assert.Equal("album:AlbumA", album.Id);
        Assert.Equal("Track", Assert.Single(album.Tracks).Title);
    }

    [Fact]
    public async Task HonorsFollowedAlbumCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var http = CreateClient(_ => throw new InvalidOperationException("Request should be canceled."));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new QqMusicApiClient(http).GetFollowedAlbumsAsync(Authentication, cancellation.Token));
    }

    [Theory]
    [InlineData("{\"songnum\":1,\"songlist\":[{\"songmid\":\"a\",\"songname\":\"A\"}]}", true)]
    [InlineData("{\"total_song_num\":0,\"songlist\":[]}", true)]
    [InlineData("{\"songnum\":2,\"songlist\":[{\"songmid\":\"a\",\"songname\":\"A\"}]}", false)]
    [InlineData("{\"songnum\":1,\"songlist\":[{\"songname\":\"Missing ID\"}]}", false)]
    [InlineData("{\"songnum\":0}", false)]
    [InlineData("{\"songlist\":[]}", false)]
    public async Task ConfirmsPlaylistCompletenessOnlyWithFullMappedMembership(string playlistJson, bool complete)
    {
        using var http = CreateClient(_ => Json("{\"code\":0,\"cdlist\":[" + playlistJson + "]}"));
        var playlist = await new QqMusicApiClient(http).GetPlaylistAsync(Authentication, "123", default);
        Assert.NotNull(playlist);
        Assert.Equal(complete, playlist.IsComplete);
    }

    private static HttpResponseMessage AlbumPage(IEnumerable<int> ids, int hasMore) => Json(JsonSerializer.Serialize(new
    {
        code = 0,
        data = new
        {
            has_more = hasMore,
            albumlist = ids.Select(id => new { albummid = $"Album{id}", albumname = $"Album {id}", songnum = 1 })
        }
    }));

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond));

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
