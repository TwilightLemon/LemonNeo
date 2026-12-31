using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteasePlaybackTests
{
    [Fact]
    public async Task RegisteredSourceUsesTheCurrentLoginAndStopsAfterSignOut()
    {
        var context = new TestPluginContext();
        var requests = 0;
        var handler = new TestHandler(request =>
        {
            Assert.Equal("MUSIC_U=test", Assert.Single(request.Headers.GetValues("Cookie")));
            if (request.RequestUri!.AbsolutePath == "/api/nuser/account/get")
                return """{"code":200,"profile":{"userId":123}}""";

            Assert.Equal("/api/song/enhance/player/url", request.RequestUri.AbsolutePath);
            requests++;
            return """{"code":200,"data":[{"id":42,"url":"https://example.invalid/full","br":320000}]}""";
        });
        var plugin = new NeteaseUserPlugin(handler);
        await plugin.InitializeAsync(context, default);
        var source = Assert.Single(context.Providers.OfType<IPlaybackProvider>());
        var identity = new ExternalMusicIdentity([new("netease", "42", "song-id")]);
        Assert.Null(await source.ResolvePlaybackAsync(identity, AudioQuality.High));

        await plugin.AuthenticateAsync(new(AuthMethod.Cookie, new Dictionary<string, string> { ["cookie"] = "MUSIC_U=test" }));
        var result = Assert.IsType<HttpPlaybackSource>(await source.ResolvePlaybackAsync(identity, AudioQuality.High));
        Assert.DoesNotContain("Cookie", result.Headers.Keys);
        await plugin.SignOutAsync();
        Assert.Null(await source.ResolvePlaybackAsync(identity, AudioQuality.High));
        Assert.Equal(1, requests);
        await plugin.ShutdownAsync(default);
        Assert.True(handler.IsDisposed);
    }

    private static JsonElement Result(string row) =>
        JsonSerializer.Deserialize<JsonElement>($$"""{"code":200,"data":[{{row}}]}""");

    [Fact]
    public async Task AccountCanReceiveFullTrackEvenWithMembershipFlag()
    {
        var source = await NeteasePlaybackProvider.ResolveAuthorizedAsync("42", AudioQuality.High, (path, _) =>
        {
            Assert.Contains("ids=%5B42%5D&br=320000", path);
            return Task.FromResult(Result("""
                {"id":42,"code":200,"fee":1,"url":"https://example.invalid/full","br":320000,"freeTrialInfo":null}
                """));
        }, default);
        Assert.NotNull(source);
        Assert.Equal(AudioQuality.High, source.Quality);
        Assert.DoesNotContain("Cookie", source.Headers.Keys);
        Assert.Equal(320, source.BitrateKbps);
    }

    [Fact]
    public async Task ReportsPassiveDowngradeWithoutAnotherRequest()
    {
        var calls = 0;
        var source = await NeteasePlaybackProvider.ResolveAuthorizedAsync("42", AudioQuality.Lossless, (path, _) =>
        {
            calls++;
            Assert.EndsWith("br=999000", path);
            return Task.FromResult(Result("""{"id":"42","url":"https://example.invalid/full","br":"128000"}"""));
        }, default);
        Assert.Equal(1, calls);
        Assert.Equal(AudioQuality.Low, source?.Quality);
    }

    [Theory]
    [InlineData("""{"id":42,"code":503,"url":null}""")]
    [InlineData("""{"id":42,"fee":1,"url":null}""")]
    [InlineData("""{"id":42,"fee":4,"url":null}""")]
    [InlineData("""{"id":42,"code":404,"url":null}""")]
    [InlineData("""{"id":42,"url":"https://example.invalid/preview","freeTrialInfo":{}}""")]
    [InlineData("""{"id":22,"url":"https://example.invalid/other"}""")]
    public async Task UnavailableNeverRetriesAtAnotherQuality(string row)
    {
        var calls = 0;
        var source = await NeteasePlaybackProvider.ResolveAuthorizedAsync("42", AudioQuality.HiRes, (path, _) =>
        {
            calls++;
            Assert.EndsWith("br=1999000", path);
            return Task.FromResult(Result(row));
        }, default);
        Assert.Equal(1, calls);
        Assert.Null(source);
    }
}
