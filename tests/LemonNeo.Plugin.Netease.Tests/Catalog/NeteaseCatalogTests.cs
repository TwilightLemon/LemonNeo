using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteaseCatalogTests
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
        var plugin = new NeteaseUserPlugin(new ArtistHandler("""
            {"code":200,"total":120,"more":false,"songs":[null,{"id":3,"name":"Song","dt":125000,
            "ar":[{"id":42,"name":"Singer"},{"id":8,"name":"Guest"}],"al":{"id":6,"name":"Album"}}]}
            """));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        var page = await plugin.GetArtistTracksAsync("42", 2);
        Assert.Equal(120, page.TotalCount);
        Assert.False(page.HasMore);
        var track = Assert.Single(page.Tracks);
        Assert.Equal(["42", "8"], track.Artists.Select(a => a.Id?.RemoteId));
        Assert.Equal(TimeSpan.FromSeconds(125), track.Duration);
        Assert.Equal("3", Assert.Single(track.ExternalIds).Value);
        Assert.Empty((await plugin.GetArtistTracksAsync("bad", 1)).Tracks);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => plugin.GetArtistTracksAsync("42", 0));
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("""{"code":200,"total":90}""")]
    [InlineData("""{"code":200,"songs":[{}]}""")]
    [InlineData("""{"code":200,"more":true,"songs":[]}""")]
    public async Task InvalidArtistPagesDoNotLookEmpty(string body)
    {
        var plugin = new NeteaseUserPlugin(new ArtistHandler(body));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetArtistTracksAsync("42", 2));
        await plugin.ShutdownAsync(default);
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
}
