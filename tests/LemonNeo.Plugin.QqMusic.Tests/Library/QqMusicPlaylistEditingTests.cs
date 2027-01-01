using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicPlaylistEditingTests
{
    private static readonly QqMusicCredentials Session = new("qm_keyst=test; musickey=test; tmeLoginType=2", "1234", 5381, "0123456789");

    [Theory]
    [InlineData(901)]
    [InlineData(201)]
    public async Task ReorderSendsAllNumericSongPairsInTargetOrder(int directory)
    {
        var writes = new List<JsonElement>();
        using var http = CreateClient(request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json("""
                    {"code":0,"cdlist":[{"dissid":"123","disstid":"718","songnum":3,"songlist":[
                        {"songmid":"a","songid":11,"songname":"A","songtype":1},
                        {"songmid":"b","songid":22,"songname":"B","type":111},
                        {"songmid":"c","songid":33,"songname":"C","type":3}]}]}
                    """);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            if (body.RootElement.TryGetProperty("req", out _))
                return Json(JsonSerializer.Serialize(new { code = 0, req = new { code = 0, data = new
                    { v_playlist = new[] { new { tid = 718, dirId = directory, dirName = "Trips" } } } } }));
            var write = body.RootElement.GetProperty("req_0");
            Assert.Equal("SeqSonglist", write.GetProperty("method").GetString());
            writes.Add(write.GetProperty("param").Clone());
            return Json("""{"code":0,"req_0":{"code":0,"data":{"retCode":0}}}""");
        });
        var api = new QqMusicApiClient(http);
        var change = new PlaylistOrderChange(new(["a", "b", "c"]), ["b", "a", "c"]);
        Assert.Equal(PlaylistReorderResult.ReadOnly, await api.ReorderTracksAsync(Session, "playlist:719", change, default));
        Assert.Equal(PlaylistReorderResult.Accepted, await api.ReorderTracksAsync(Session, "playlist:718", change, default));
        var param = Assert.Single(writes);
        Assert.Equal(directory, param.GetProperty("dirId").GetInt32());
        Assert.Equal(718, param.GetProperty("tid").GetInt32());
        var pairs = param.GetProperty("v_songPair").EnumerateArray().ToArray();
        Assert.Equal([22, 11, 33], pairs.Select(row => row.GetProperty("songId").GetInt32()));
        Assert.Equal([111, 0, 1], pairs.Select(row => row.GetProperty("songType").GetInt32()));
    }

    [Fact]
    public async Task OwnedDirectoryIdsComeFromTheAssetReadApi()
    {
        string? method = null;
        using var http = CreateClient(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            method = body.RootElement.GetProperty("req").GetProperty("method").GetString();
            return Json("""
                {"code":0,"req":{"code":0,"data":{"v_playlist":[
                  {"tid":718,"dirId":901,"dirName":"Trips","songNum":2,"picUrl":"//y.gtimg.cn/cover.jpg"},
                  {"tid":719,"dirId":902,"dirName":"我喜欢","songNum":5}
                ]}}}
                """);
        });
        var lists = await new QqMusicApiClient(http).GetOwnedPlaylistsAsync(Session, default);
        Assert.Equal("GetPlaylistByUin", method);
        Assert.Equal(["playlist:718", "playlist:719"], lists.Select(item => item.Summary.Id));
        Assert.Equal(["901", "902"], lists.Select(item => item.DirectoryId));
        Assert.Equal("Trips", lists[0].Summary.Name);
        Assert.Equal(2, lists[0].Summary.TrackCount);
        Assert.True(lists[0].Summary.IsEditable);
        Assert.False(lists[0].Summary.IsFavorites);
        Assert.False(lists[1].Summary.IsFavorites);
        Assert.False(lists[1].Summary.IsEditable);
        Assert.Equal("https://y.gtimg.cn/cover.jpg", lists[0].Summary.ArtworkUri?.AbsoluteUri);
    }

    [Fact]
    public async Task CreateDeleteAndRenameUseOwnedDirectoryId()
    {
        var methods = new List<(string Method, JsonElement Param)>();
        using var http = CreateClient(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            var node = body.RootElement.TryGetProperty("req_0", out var write) ? write : body.RootElement.GetProperty("req");
            var method = node.GetProperty("method").GetString()!;
            var param = node.GetProperty("param").Clone();
            methods.Add((method, param));
            if (method == "GetPlaylistByUin")
                return Json("""{"code":0,"req":{"code":0,"data":{"v_playlist":[{"tid":718,"dirId":901,"dirName":"Trips"}]}}}""");
            if (method == "AddPlaylist")
                return Json("""{"code":0,"req_0":{"code":0,"data":{"retCode":0,"result":{"tid":9001,"dirId":8001,"dirName":"New"}}}}""");
            return Json("""{"code":0,"req_0":{"code":0,"data":{"retCode":0}}}""");
        });
        var api = new QqMusicApiClient(http);
        var created = await api.CreatePlaylistAsync(Session, "New", default);
        Assert.Equal("playlist:9001", created.Id);
        Assert.True(created.IsEditable);
        await api.UpdatePlaylistAsync(Session, "playlist:718", "Renamed", "Description", default);
        await api.DeletePlaylistAsync(Session, "playlist:718", default);
        Assert.Equal(["AddPlaylist", "GetPlaylistByUin", "EditPlaylist", "GetPlaylistByUin", "DelPlaylist"],
            methods.Select(item => item.Method));
        Assert.Equal("New", methods[0].Param.GetProperty("dirName").GetString());
        Assert.Equal(901, methods[2].Param.GetProperty("dirId").GetInt32());
        Assert.Equal(15, methods[2].Param.GetProperty("mask").GetInt32());
        Assert.Equal("Renamed", methods[2].Param.GetProperty("dirNewName").GetString());
        Assert.Equal("Description", methods[2].Param.GetProperty("dirNewDesc").GetString());
        Assert.Equal(901, methods[4].Param.GetProperty("dirId").GetInt32());
    }

    [Fact]
    public async Task AddAndRemoveSongsSendNativeIdsAgainstTheCreatedPlaylist()
    {
        var writes = new List<(string Method, JsonElement Param)>();
        using var http = CreateClient(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            var root = body.RootElement;
            if (root.TryGetProperty("req", out var read) && read.GetProperty("method").GetString() == "GetPlaylistByUin")
                return Json("""{"code":0,"req":{"code":0,"data":{"v_playlist":[{"tid":718,"dirId":901,"dirName":"Trips"}]}}}""");
            var write = root.GetProperty("req_0");
            Assert.Equal(2090756197, root.GetProperty("comm").GetProperty("g_tk").GetInt64());
            Assert.Equal(2090756197, root.GetProperty("comm").GetProperty("g_tk_new_20200303").GetInt64());
            writes.Add((write.GetProperty("method").GetString()!, write.GetProperty("param").Clone()));
            return Json("""{"code":0,"req_0":{"code":0,"data":{"retCode":0}}}""");
        });
        var api = new QqMusicApiClient(http);
        var track = new Track
        {
            Id = new("qqmusic", "SongMid"), Title = "Song",
            ExternalIds = [new("qqmusic", "SongMid", "song-mid"), new("qqmusic", "377", "song-id")]
        };
        await api.ChangePlaylistTracksAsync(Session, "playlist:718", track.ExternalIdentities, add: true, default);
        await api.ChangePlaylistTracksAsync(Session, "playlist:718", track.ExternalIdentities, add: false, default);
        Assert.Equal(["AddSonglist", "DelSonglist"], writes.Select(item => item.Method));
        foreach (var (_, param) in writes)
        {
            Assert.Equal(901, param.GetProperty("dirId").GetInt32());
            Assert.Equal(718, param.GetProperty("tid").GetInt32());
            Assert.True(param.GetProperty("bFmtUtf8").GetBoolean());
            Assert.Equal(377, param.GetProperty("v_songInfo")[0].GetProperty("songId").GetInt32());
            Assert.Equal(0, param.GetProperty("v_songInfo")[0].GetProperty("songType").GetInt32());
        }
    }

    [Fact]
    public async Task FollowedListsAndFavoritesAreNotReportedAsEditable()
    {
        using var http = CreateClient(_ => Json("""
            {"code":0,"req":{"code":0,"data":{"v_playlist":[
              {"tid":718,"dirId":901,"dirName":"Trip"},
              {"tid":201,"dirId":201,"dirName":"我喜欢"}
            ]}}}
            """));
        var lists = await new QqMusicApiClient(http).GetOwnedPlaylistsAsync(Session, default);
        Assert.True(lists[0].Summary.IsEditable);
        Assert.False(lists[0].Summary.IsFavorites);
        Assert.True(lists[1].Summary.IsFavorites);
    }

    [Theory]
    [InlineData("""{"code":0,"retCode":4,"req_0":{"code":0}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"retCode":4,"data":{"retCode":0}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"retCode":4}}}""")]
    public async Task RejectedWriteIsReported(string response)
    {
        using var http = CreateClient(request =>
        {
            var body = request.Content!.ReadAsStringAsync().Result;
            return body.Contains("GetPlaylistByUin", StringComparison.Ordinal)
                ? Json("""{"code":0,"req":{"code":0,"data":{"v_playlist":[{"tid":718,"dirId":901,"dirName":"Trip"}]}}}""")
                : Json(response);
        });
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            new QqMusicApiClient(http).DeletePlaylistAsync(Session, "playlist:718", default));
        Assert.Equal("QQ Music DelPlaylist returned retCode 4.", error.Message);
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond));

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
