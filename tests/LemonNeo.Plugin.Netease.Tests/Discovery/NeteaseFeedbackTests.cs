using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteaseFeedbackTests
{
    [Theory]
    [InlineData("42", 1)]
    [InlineData("43", 0)]
    public async Task RestoredCookieMustBelongToTheOptedInUser(string actualUser, int posts)
    {
        var handler = new HistoryHandler(actualUser);
        var context = new TestPluginContext();
        context.Register(nameof(AccountSettings), new AccountSettings("42"));
        context.Secrets["music-163-cookie"] = "MUSIC_U=test";
        var plugin = new NeteaseUserPlugin(handler);
        await plugin.InitializeAsync(context, default);
        var record = new ListeningRecord(new([new("netease", "72", "song-id")]), TimeSpan.FromSeconds(3), null, false);
        var send = plugin.ReportListeningAsync("42", record, default);
        if (posts == 0) await Assert.ThrowsAsync<ProviderException>(() => send);
        else await send;
        Assert.Equal(posts, handler.Posts);
        await plugin.ShutdownAsync(default);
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
}
