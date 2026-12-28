using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouPlaybackTests
{
    private const string Hash = "abcde1234567890fabcde1234567890f";
    private static readonly ExternalMusicIdentity Recording = new([
        new("kugou", Hash, "audio-hash"), new("kugou", "616759247", "song-id")
    ]);

    [Fact]
    public async Task LosslessUsesProvidedRecordingForBothAuthorizationAndPlayback()
    {
        var context = KugouAuthenticationTests.SignedIn();
        var authorizations = 0;
        var requests = 0;
        // FLAC STREAMINFO for 16-bit stereo at 44.1 kHz.
        var header = Convert.FromBase64String("ZkxhQ4AAACIQABAAAAAOAAAOCsRC8AAAEADOM4/miZd4qs/ChBTy2UmL");
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            var uri = request.RequestUri!;
            switch (uri.AbsolutePath)
            {
                case "/v3/get_my_info": return """{"data":{"userid":42}}""";
                case "/v1/user_verify": return """{"data":{"auth":"user-grant"}}""";
                case "/v1/authorization":
                    authorizations++;
                    Assert.Contains("hash=" + Hash, uri.Query);
                    Assert.Contains("album_audio_id=616759247", uri.Query);
                    return """{"data":{"auth":"song-grant","open_time":1}}""";
                case "/tracker/v5/url":
                    requests++;
                    Assert.Contains("album_audio_id=616759247", uri.Query);
                    Assert.Contains("album_id=0", uri.Query);
                    Assert.Contains("quality=flac", uri.Query);
                    return """{"url":["https://example.org/audio.flac"],"bitRate":0,"extName":"flac"}""";
                default: throw new InvalidOperationException();
            }
        }, header));
        await plugin.InitializeAsync(context, default);
        var playback = Assert.Single(context.Providers.OfType<IPlaybackProvider>());
        var source = Assert.IsType<HttpPlaybackSource>(await playback.ResolvePlaybackAsync(Recording, AudioQuality.Lossless));
        Assert.Equal(AudioQuality.Lossless, source.Quality);
        Assert.Null(source.BitrateKbps);
        Assert.Equal(1, authorizations);
        Assert.Equal(1, requests);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("kugou", "audio-hash", Hash)]
    [InlineData("kugou", "song-id", "616759247")]
    [InlineData("qqmusic", "audio-hash", Hash)]
    public async Task IncompleteRecordingDoesNotTriggerARepairLookup(string ns, string kind, string value)
    {
        var plugin = new KugouUserPlugin(new TestHandler(request =>
            request.RequestUri!.AbsolutePath == "/v3/get_my_info"
                ? """{"data":{"userid":42}}""" : throw new InvalidOperationException()));
        var context = KugouAuthenticationTests.SignedIn();
        await plugin.InitializeAsync(context, default);
        var playback = Assert.Single(context.Providers.OfType<IPlaybackProvider>());
        Assert.Null(await playback.ResolvePlaybackAsync(new([new(ns, value, kind)]), AudioQuality.High));
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(AudioQuality.Automatic, "high")]
    [InlineData(AudioQuality.HiRes, "high")]
    [InlineData(AudioQuality.Lossless, "flac")]
    [InlineData(AudioQuality.High, "320")]
    [InlineData(AudioQuality.Low, "128")]
    public async Task OnlyRequestsSelectedQualityAndReportsDowngrade(AudioQuality requested, string quality)
    {
        var context = KugouAuthenticationTests.SignedIn();
        var requests = 0;
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            var uri = request.RequestUri!;
            Assert.Equal("https", uri.Scheme);
            Assert.Contains("userid=42", uri.Query);
            switch (uri.AbsolutePath)
            {
                case "/v3/get_my_info": return """{"data":{"userid":42}}""";
                case "/v2/get_res_privilege/lite":
                    Assert.NotEqual(AudioQuality.Low, requested);
                    return """{"data":[]}""";
                case "/v1/user_verify": return """{"data":{"auth":"user-grant"}}""";
                case "/v1/authorization":
                    Assert.Contains("authorization=user-grant", uri.Query);
                    return """{"data":{"auth":"song-grant","open_time":1}}""";
                case "/tracker/v5/url":
                    requests++;
                    Assert.Contains("quality=" + quality, uri.Query);
                    Assert.Contains("auth=song-grant", uri.Query);
                    return """{"url":["https://example.org/audio.mp3"],"bitRate":128,"extName":"mp3"}""";
                default: throw new InvalidOperationException();
            }
        }));
        await plugin.InitializeAsync(context, default);
        var playback = Assert.Single(context.Providers.OfType<IPlaybackProvider>());
        Assert.Null(await playback.ResolvePlaybackAsync(Recording, AudioQuality.Medium));
        var source = Assert.IsType<HttpPlaybackSource>(
            await playback.ResolvePlaybackAsync(Recording, requested));
        Assert.Equal(AudioQuality.Low, source.Quality);
        Assert.DoesNotContain("private-token", source.Uri.AbsoluteUri);
        Assert.DoesNotContain("Cookie", source.Headers.Keys);
        Assert.Equal(1, requests);
        Assert.Null(playback.SignedOutAccountId);
        await plugin.SignOutAsync();
        Assert.Equal("kugou", playback.SignedOutAccountId);
        Assert.Null(await playback.ResolvePlaybackAsync(Recording, AudioQuality.Automatic));
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("""{"url":["https://example.org/preview.mp3"],"is_free_part":1}""")]
    [InlineData("""{"url":"https://example.org/trial.mp3","is_trial":1}""")]
    [InlineData("""{"data":{"url":"https://example.org/clip.mp3"},"is_clip":true}""")]
    [InlineData("""{"url":"https://example.org/expired.mp3","expire":1600000000}""")]
    [InlineData("""{"url":"https://example.org/protected.kgm"}""")]
    [InlineData("""{"url":["file:///song.flac"]}""")]
    [InlineData("""{"url":[],"status":0}""")]
    public async Task UnsupportedOrPartialAudioIsUnavailable(string json)
    {
        using var http = new HttpClient(new TestHandler(_ => throw new InvalidOperationException()));
        var result = await KugouPlaybackProvider.ReadSourceAsync(http, JsonSerializer.Deserialize<JsonElement>(json), default);
        Assert.Null(result);
    }
}
