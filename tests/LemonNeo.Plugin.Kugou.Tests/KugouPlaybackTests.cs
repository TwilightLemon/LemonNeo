using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouPlaybackTests
{
    private static readonly MusicItemId Recording = new("kugou-playback", "abcde1234567890fabcde1234567890f");

    [Theory]
    [InlineData("kugou", "90123912", false)]
    [InlineData("qqmusic", "0", false)]
    [InlineData("local", "0", true)]
    public async Task LosslessUsesTheMatchingRecordingForBothAuthorizationAndPlayback(
        string provider, string expectedAlbumId, bool hashOnly)
    {
        var context = KugouAuthenticationTests.SignedIn();
        var track = new Track
        {
            Id = new(provider, provider == "kugou" ? "616759247" : "222"),
            Title = "Song",
            Album = new AlbumRef { Id = new MusicItemId(provider, "90123912"), Title = "Album" },
            ExternalIds =
            [
                new("kugou", Recording.RemoteId, "audio-hash"),
                new(hashOnly ? "qqmusic" : "kugou", "616759247", "song-id")
            ]
        };
        var lookups = 0;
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
                case "/v2/get_res_privilege/lite":
                    lookups++;
                    Assert.Equal(HttpMethod.Post, request.Method);
                    return """
                        {"data":[
                            {"hash":"11111111111111111111111111111111","album_audio_id":333},
                            {"hash":"ABCDE1234567890FABCDE1234567890F","album_audio_id":616759247,
                             "album_id":0,"privilege":10,"status":0}
                        ]}
                        """;
                case "/v1/user_verify": return """{"data":{"auth":"user-grant"}}""";
                case "/v1/authorization":
                    authorizations++;
                    Assert.Contains("hash=" + Recording.RemoteId, uri.Query);
                    Assert.Contains("album_audio_id=616759247", uri.Query);
                    return """{"data":{"auth":"song-grant","open_time":1}}""";
                case "/tracker/v5/url":
                    requests++;
                    Assert.Contains("album_audio_id=616759247", uri.Query);
                    Assert.Contains("album_id=" + expectedAlbumId, uri.Query);
                    Assert.Contains("quality=flac", uri.Query);
                    return """{"url":["https://example.org/audio.flac"],"bitRate":0,"extName":"flac"}""";
                default: throw new InvalidOperationException();
            }
        }, header));
        await plugin.InitializeAsync(context, default);
        var playback = Assert.Single(context.Providers.OfType<IPlaybackProvider>());
        var source = Assert.IsType<HttpPlaybackSource>(await playback.ResolveTrackPlaybackAsync(
            Recording, track, new PlaybackRequest(AudioQuality.Lossless) { RequireExactQuality = true }));
        Assert.Equal(AudioQuality.Lossless, source.Quality);
        Assert.Null(source.BitrateKbps);
        Assert.Equal(hashOnly ? 1 : 0, lookups);
        Assert.Equal(1, authorizations);
        Assert.Equal(1, requests);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("audio-hash", "11111111111111111111111111111111")]
    [InlineData("song-id", "999")]
    public void ConflictingIdentityDoesNotReuseSongOrAlbumIds(string kind, string value)
    {
        var track = new Track
        {
            Id = new("kugou", "123"), Title = "Another recording",
            Album = new AlbumRef { Id = new MusicItemId("kugou", "456"), Title = "Album" },
            ExternalIds = [new("kugou", value, kind)]
        };
        Assert.Equal(new KugouRecording(Recording.RemoteId), KugouRecording.FromTrack(Recording.RemoteId, track));
    }

    [Theory]
    [InlineData("""{"status":0,"errcode":500}""")]
    [InlineData("""{"data":[{"hash":"abcde1234567890fabcde1234567890f","album_id":789,"album_audio_id":123}]}""")]
    [InlineData("""{"data":[{"hash":"abcde1234567890fabcde1234567890f","album_id":456,"album_audio_id":0}]}""")]
    public async Task FailedOrConflictingLookupPreservesKnownIdentity(string response)
    {
        using var http = new HttpClient(new TestHandler(_ => response));
        var api = new KugouApiClient(http, "mid");
        var session = new KugouSession("42", "private-token", "mid", null);
        var recording = new KugouRecording(Recording.RemoteId, AlbumId: "456");
        Assert.Equal(recording, await recording.ResolveSongIdAsync(api, session, "flac", default));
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
        Assert.Equal([AudioQuality.Automatic, AudioQuality.HiRes, AudioQuality.Lossless, AudioQuality.High,
            AudioQuality.Low], playback.SelectableQualities);
        Assert.Null(await playback.ResolvePlaybackAsync(Recording, new PlaybackRequest(AudioQuality.Medium)));
        var source = Assert.IsType<HttpPlaybackSource>(
            await playback.ResolvePlaybackAsync(Recording, new PlaybackRequest(requested)));
        Assert.Equal(AudioQuality.Low, source.Quality);
        Assert.DoesNotContain("private-token", source.Uri.AbsoluteUri);
        Assert.DoesNotContain("Cookie", source.Headers.Keys);
        Assert.Equal(1, requests);
        await plugin.SignOutAsync();
        Assert.Null(await playback.ResolvePlaybackAsync(Recording, new PlaybackRequest()));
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
