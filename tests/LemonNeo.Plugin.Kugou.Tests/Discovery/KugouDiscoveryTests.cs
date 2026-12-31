using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Xunit;
using static LemonNeo.Plugin.Kugou.Tests.KugouFixture;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouDiscoveryTests
{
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
}
