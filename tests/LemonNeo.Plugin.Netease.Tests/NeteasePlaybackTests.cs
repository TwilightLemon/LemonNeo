using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteasePlaybackTests
{
    private static JsonElement Result(string row) =>
        JsonSerializer.Deserialize<JsonElement>($$"""{"code":200,"data":[{{row}}]}""");

    [Fact]
    public async Task AccountCanReceiveFullTrackEvenWithMembershipFlag()
    {
        var source = await NeteaseUserPlugin.ResolveAuthorizedAsync("42", AudioQuality.High, (path, _) =>
        {
            Assert.Contains("ids=%5B42%5D&br=320000", path);
            return Task.FromResult(Result("""
                {"id":42,"code":200,"fee":1,"url":"https://example.invalid/full","br":320000,"freeTrialInfo":null}
                """));
        }, default);
        Assert.Equal(AudioQuality.High, source.Quality);
        Assert.DoesNotContain("Cookie", source.Headers.Keys);
        Assert.Equal(320, source.BitrateKbps);
    }

    [Fact]
    public async Task ServiceFailureDoesNotRetryAnotherBitrateOrBlameMembership()
    {
        var calls = 0;
        var error = await Assert.ThrowsAsync<PlaybackSourceUnavailableException>(() =>
            NeteaseUserPlugin.ResolveAuthorizedAsync("42", AudioQuality.High, (_, _) =>
            {
                calls++;
                return Task.FromResult(Result("""{"id":42,"fee":1,"code":503,"url":null}"""));
            }, default));
        Assert.Equal(PlaybackIssue.SourceError, error.Issue);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task TriesStandardOnceAndReportsRealTierWhenHigherQualityIsPreview()
    {
        var calls = 0;
        var result = await NeteaseUserPlugin.ResolveAuthorizedAsync("42", AudioQuality.Lossless, (path, _) =>
        {
            calls++;
            if (calls == 1) return Task.FromResult(Result("""
                {"id":42,"fee":8,"url":"https://example.invalid/preview","freeTrialInfo":{"start":0,"end":45}}
                """));
            Assert.EndsWith("br=128000", path);
            return Task.FromResult(Result("""
                {"id":"42","fee":8,"url":"https://example.invalid/full","br":"128000"}
                """));
        }, default);
        Assert.Equal(2, calls);
        Assert.Equal("/full", result.Uri.AbsolutePath);
        Assert.Equal(AudioQuality.Low, result.Quality);
    }

    [Theory]
    [InlineData("""{"id":42,"fee":1,"url":null}""", PlaybackIssue.Membership)]
    [InlineData("""{"id":42,"fee":4,"url":null}""", PlaybackIssue.Purchase)]
    [InlineData("""{"id":42,"code":404,"url":null}""", PlaybackIssue.Unavailable)]
    [InlineData("""{"id":42,"url":"https://example.invalid/preview","freeTrialInfo":{}}""", PlaybackIssue.PreviewOnly)]
    [InlineData("""{"id":22,"url":"https://example.invalid/other"}""", PlaybackIssue.SourceError)]
    public async Task NeverTreatsDeniedPreviewOrMismatchedDataAsFullAudio(string row, PlaybackIssue expected)
    {
        var calls = 0;
        var error = await Assert.ThrowsAsync<PlaybackSourceUnavailableException>(() =>
            NeteaseUserPlugin.ResolveAuthorizedAsync("42", AudioQuality.Low, (_, _) =>
            {
                calls++;
                return Task.FromResult(Result(row));
            }, default));
        Assert.Equal(1, calls);
        Assert.Equal(expected, error.Issue);
    }
}
