using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteaseDiscoveryTests
{
    [Fact]
    public void AlbumPopularityUsesExactAlbumIdsAndPreservesChronologicalTies()
    {
        var provider = new NeteaseUserPlugin();
        var releases = new ArtistAlbumPage(Enumerable.Range(1, 3).Select(n =>
            new Album { Id = new("netease", n.ToString()), Title = "Same title" }).ToArray(), false, 3);
        var songs = new[] { "2", "3", "3" }.Select((id, i) => new Track
        {
            Id = new("netease", i.ToString()), Title = "Song", Album = new() { Id = new("netease", id), Title = "Same title" }
        }).ToArray();
        var sorted = provider.ArrangeAlbums(releases, ArtistSort.Popular, songs);
        Assert.Equal(["3", "2", "1"], sorted.Albums.Select(a => a.Id.RemoteId));
        Assert.NotNull(sorted.SortDescription);
        Assert.Same(releases, provider.ArrangeAlbums(releases, ArtistSort.Latest, songs));
        Assert.Equal(["2", "1", "3"], provider.ArrangeAlbums(releases, ArtistSort.Popular, [songs[0]])
            .Albums.Select(a => a.Id.RemoteId));
    }

    [Fact]
    public async Task ArtistTracksUsePublicOffsetAndRespectMore()
    {
        using var http = new HttpClient(new ArtistHandler("""
            {"code":200,"total":120,"more":false,"songs":[null,{"id":3,"name":"Song","dt":125000,
            "ar":[{"id":42,"name":"Singer"},{"id":8,"name":"Guest"}],"al":{"id":6,"name":"Album"}}]}
            """));
        var plugin = new NeteaseUserPlugin();
        await plugin.RestoreSessionAsync(http, null, new AccountSettings(), default);
        var page = await plugin.GetArtistTracksAsync("42", 2);
        Assert.Equal(120, page.TotalCount);
        Assert.False(page.HasMore);
        var track = Assert.Single(page.Tracks);
        Assert.Equal(["42", "8"], track.Artists.Select(a => a.Id?.RemoteId));
        Assert.Equal(TimeSpan.FromSeconds(125), track.Duration);
        Assert.Equal("3", Assert.Single(track.ExternalIds).Value);
        Assert.Empty((await plugin.GetArtistTracksAsync("bad", 1)).Tracks);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => plugin.GetArtistTracksAsync("42", 0));
    }

    [Theory]
    [InlineData("""{"code":200,"total":90}""")]
    [InlineData("""{"code":200,"songs":[{}]}""")]
    [InlineData("""{"code":200,"more":true,"songs":[]}""")]
    public async Task InvalidArtistPagesDoNotLookEmpty(string body)
    {
        using var http = new HttpClient(new ArtistHandler(body));
        var plugin = new NeteaseUserPlugin();
        await plugin.RestoreSessionAsync(http, null, new AccountSettings(), default);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetArtistTracksAsync("42", 2));
    }

    private sealed class ArtistHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Assert.Equal("/api/v1/artist/songs", uri.AbsolutePath);
            Assert.Contains("id=42", uri.Query);
            Assert.Contains("limit=50", uri.Query);
            Assert.Contains("offset=50", uri.Query);
            Assert.Contains("order=hot", uri.Query);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData("42", 1)]
    [InlineData("43", 0)]
    public async Task RestoredCookieMustBelongToTheOptedInUser(string actualUser, int posts)
    {
        var handler = new HistoryHandler(actualUser);
        using var client = new HttpClient(handler);
        var plugin = new NeteaseUserPlugin();
        await plugin.RestoreSessionAsync(client, "MUSIC_U=test", new AccountSettings("42"), default);
        var record = new ListeningRecord(new([new("netease", "72", "song-id")]), TimeSpan.FromSeconds(3), null, false);
        var send = plugin.ReportListeningAsync("42", record, default);
        if (posts == 0) await Assert.ThrowsAsync<ProviderException>(() => send);
        else await send;
        Assert.Equal(posts, handler.Posts);
    }

    private sealed class HistoryHandler(string user) : HttpMessageHandler
    {
        internal int Posts;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/feedback/weblog") Posts++;
            var json = path == "/api/nuser/account/get"
                ? $$$"""{"code":200,"profile":{"userId":{{{user}}}}}"""
                : """{"code":200}""";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData(true, "playend")]
    [InlineData(false, "interrupt")]
    public void ListeningUsesTheResolvedSongAndElapsedSeconds(bool completed, string end)
    {
        var record = new ListeningRecord(new([new("netease", "72", "song-id")]),
            TimeSpan.FromSeconds(15.8), TimeSpan.FromSeconds(180), completed);
        using var json = JsonDocument.Parse(NeteaseUserPlugin.ListeningLog(record));
        var play = json.RootElement[0].GetProperty("json");
        Assert.Equal("72", play.GetProperty("id").GetString());
        Assert.Equal(15, play.GetProperty("time").GetInt32());
        Assert.Equal(end, play.GetProperty("end").GetString());
        Assert.Throws<ProviderException>(() => NeteaseUserPlugin.ListeningLog(
            record with { Recording = new([new("kugou", "72", "song-id")]) }));
    }

    [Theory]
    [InlineData(DiscoveryKind.Daily)]
    [InlineData(DiscoveryKind.Radio)]
    [InlineData(DiscoveryKind.NewSongs)]
    public void MapsSongListsAndSkipsUnavailableEntries(DiscoveryKind kind)
    {
        const string songs = """
            [null,{},{"id":456,"name":"Song","ar":[{"name":"Artist"}],"al":{"name":"Album","picUrl":"https://example.org/a"}}]
            """;
        using var doc = JsonDocument.Parse(kind == DiscoveryKind.Daily
            ? $$$"""{"data":{"dailySongs":{{{songs}}}}}""" : $$"""{"data":{{songs}}}""");
        var track = Assert.Single(NeteaseUserPlugin.MapDiscovery(kind, doc.RootElement).Tracks);
        Assert.Equal(kind == DiscoveryKind.NewSongs ? 50 : (int?)null,
            NeteaseUserPlugin.MapDiscovery(kind, doc.RootElement).LocalPageSize);
        Assert.Equal("456", track.Id.RemoteId);
        Assert.Equal("Artist", Assert.Single(track.Artists).Name);
        Assert.Equal("https://example.org/a", track.ArtworkUri?.AbsoluteUri);
    }

    [Theory]
    [InlineData(DiscoveryKind.Playlists, "recommend", "picUrl")]
    [InlineData(DiscoveryKind.Charts, "list", "coverImgUrl")]
    public void KeepsPlaylistIdAndCoverForDetailNavigation(DiscoveryKind kind, string key, string cover)
    {
        using var doc = JsonDocument.Parse($$"""
            {"{{key}}":[{"id":234,"name":"List","{{cover}}":"https://example.org/b","trackCount":32}]}
            """);
        var item = Assert.Single(NeteaseUserPlugin.MapDiscovery(kind, doc.RootElement).Playlists);
        Assert.Equal("234", item.Id);
        Assert.Equal(32, item.TrackCount);
        Assert.Equal("https://example.org/b", item.ArtworkUri?.AbsoluteUri);
    }

    [Fact]
    public void MapsNewAlbums()
    {
        using var doc = JsonDocument.Parse("""{"albums":[{"id":888,"name":"Album"}]}""");
        var album = Assert.Single(NeteaseUserPlugin.MapDiscovery(DiscoveryKind.NewAlbums, doc.RootElement).Albums);
        Assert.Equal("888", album.Id.RemoteId);
    }
}
