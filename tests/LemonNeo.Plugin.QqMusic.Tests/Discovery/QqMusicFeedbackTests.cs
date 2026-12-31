using System.IO.Compression;
using System.Xml.Linq;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Xunit;
using static LemonNeo.Plugin.QqMusic.Tests.QqMusicFixture;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicFeedbackTests
{
    [Fact]
    public async Task ListeningReportsActualDurationAndRejectsNegativeAcknowledgement()
    {
        Task<byte[]>? payload = null;
        using var http = CreateClient(request =>
        {
            Assert.Equal("stat6.y.qq.com", request.RequestUri!.Host);
            payload = request.Content!.ReadAsByteArrayAsync();
            return Json("""{"code":5}""");
        });
        var api = new QqMusicApiClient(http);
        var record = new ListeningRecord(new([new("qqmusic", "377", "song-id")]),
            TimeSpan.FromSeconds(32.5), TimeSpan.FromSeconds(205), false);
        await Assert.ThrowsAsync<ProviderException>(() =>
            api.SendListeningAsync(new("qm_keyst=test; musickey=test; tmeLoginType=2", "1234", 5381, "0123456789"), record, default));
        using var content = new GZipStream(new MemoryStream(await payload!), CompressionMode.Decompress);
        var item = XElement.Load(content).Element("item")!;
        Assert.Equal("377", item.Attribute("songid")?.Value);
        Assert.Equal("32", item.Attribute("time")?.Value);
        Assert.Equal("32500", item.Attribute("play_duration_mi")?.Value);
        Assert.Equal("205000", item.Attribute("audiotime")?.Value);
    }
}
