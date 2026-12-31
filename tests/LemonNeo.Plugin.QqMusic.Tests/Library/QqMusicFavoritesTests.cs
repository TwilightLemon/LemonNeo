using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;
using static LemonNeo.Plugin.QqMusic.Tests.QqMusicFixture;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicFavoritesTests
{
    private const string Favorites = """{"code":0,"req":{"code":0,"data":{"v_playlist":[{"tid":718,"dirId":201,"dirName":"我喜欢"}]}}}""";
    private const string Detail = """{"code":0,"req":{"code":0,"data":{"track_info":{"mid":"SongMid","id":377,"type":7}}}}""";
    // Deliberately stale cached Gtk and distinct tickets.
    private static readonly QqMusicCredentials MusicSession = new(
        "tmeLoginType=2; musickey=rpc-test; qqmusic_key=rpc-test; qm_keyst=web-test; uin=1234", "1234", 5381, "0123456789");
    private static readonly ExternalMusicIdentity FavoriteSong = new(
        [new("qqmusic", "SongMid", "song-mid"), new("qqmusic", "377", "song-id")]);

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
}
