using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;
using static LemonNeo.Plugin.QqMusic.Tests.QqMusicFixture;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicCatalogTests
{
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
}
