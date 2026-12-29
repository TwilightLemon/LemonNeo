using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteaseDiscoveryTests
{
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
