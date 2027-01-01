using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Lyrics;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.AppleMusic.Tests;

public sealed partial class AppleMusicTests
{
    private static readonly ExternalMusicId LyricsId = new(MusicIdNamespaces.AppleMusic, "123", "catalog-song-id");
    private const string TimedLine = """
        <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
          <p begin="00:01.000" end="00:03.000">Line test</p>
        </div></body></tt>
        """;
    private const string TimedWords = """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata"
            xmlns:i="http://music.apple.com/lyric-ttml-internal" xml:lang="en">
          <head><metadata>
            <i:translation type="subtitle" xml:lang="zh-Hans"><i:text for="L1">计时测试</i:text></i:translation>
          </metadata></head>
          <body><div>
            <p i:key="L1" begin="1.000" end="3.000"><span begin="1.000" end="1.750">Timing</span> <span begin="1.750" end="3.000">test</span><span ttm:role="x-bg"><span begin="2.000" end="2.500">Echo</span></span></p>
          </div></body>
        </tt>
        """;

    private static string LyricsJson(string? localized = null, string? syllables = null, string? lines = null,
        string songId = "123") => JsonSerializer.Serialize(new
    {
        data = new[] { new
        {
            type = "songs", id = songId, relationships = new Dictionary<string, object>
            {
                ["syllable-lyrics"] = new { data = new[] { new { attributes = new { ttmlLocalizations = localized, ttml = syllables } } } },
                ["lyrics"] = new { data = new[] { new { attributes = new { ttml = lines } } } }
            }
        } }
    });

    [Fact]
    public async Task SignedInLyricsReachHostPreviewAndPlaybackWithTimingAndTranslation()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => Detail(new { name = "Mix" }, Song);
        var registry = new Registry(plugin);
        var service = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        handler.Catalog = _ => $$"""{"data":[{{CatalogSong}}]}""";
        var track = Assert.Single((await plugin.GetPlaylistAsync("p.1"))!.Tracks);
        var match = Assert.Single(service.GetSources(track));
        Assert.Equal(LyricsId, match.Id);
        handler.Catalog = uri =>
        {
            Assert.Equal("/v1/catalog/cn/songs/123", uri.AbsolutePath);
            Assert.Contains("include[songs]=syllable-lyrics,lyrics", Uri.UnescapeDataString(uri.Query));
            Assert.Contains("extend=ttmlLocalizations", uri.Query);
            return LyricsJson(TimedWords, TimedLine, TimedLine);
        };
        var preview = await service.PreviewAsync(match);
        Assert.Empty(preview.ProviderErrors);
        Assert.Equal(plugin.Id, preview.ProviderId);
        var document = Assert.IsType<Core.Lyrics.Lyrics>(preview.Lyrics);
        Assert.Equal(LyricsId, document.SourceId);
        Assert.True(document.IsWordSynchronized);
        var line = Assert.Single(document.Lines!);
        Assert.Equal("Timing test", line.Text);
        Assert.Equal([1000, 1750], line.Words!.Select(word => word.StartTimeMs));
        Assert.Equal([1750, 3000], line.Words!.Select(word => word.EndTimeMs));
        Assert.Equal("计时测试", Assert.Single(document.TranslationLines!).Text);
        Assert.Equal("Echo", line.BackgroundLine?.Text);
        Assert.Equal(2000, line.BackgroundLine?.StartTimeMs);
        var playback = await service.GetLyricsAsync(track with { PreferredLyricsId = match.Id });
        Assert.Equal(document.Text, playback.Lyrics?.Text);
        Assert.Equal(MusicCacheIdentity.Normalize(match.Id), playback.ResolvedId);
        Assert.Equal(1, handler.Bootstraps);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task TtmlPreservesDuetAlignmentAndIndependentBackingVocals()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = _ => LyricsJson(syllables: """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <head><metadata>
                <ttm:agent xml:id="v1" type="person"/><ttm:agent xml:id="v2" type="person"/>
              </metadata></head>
              <body><div>
                <p ttm:agent="v1" begin="1.0" end="3.0">First</p>
                <p ttm:agent="v2"><span begin="2.5" end="4.0">Second</span><span ttm:role="x-bg"><span begin="3.0" end="4.5">Echo</span></span></p>
                <p ttm:agent="v1" begin="4.0" end="5.0">Last</p>
              </div></body>
            </tt>
            """);
        var document = await plugin.GetLyricsAsync(LyricsId);
        Assert.Equal([LyricsLineAlignment.Left, LyricsLineAlignment.Right, LyricsLineAlignment.Left],
            document!.Lines!.Select(line => line.Alignment));
        var background = Assert.IsType<LyricsLine>(document.Lines![1].BackgroundLine);
        Assert.Equal(LyricsLineAlignment.Right, background.Alignment);
        Assert.Equal("Echo", background.Text);
        Assert.Equal(3000, background.EffectiveStartTimeMs);
        Assert.Equal(4500, background.EffectiveEndTimeMs);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task LyricsFallBackToValidTtmlWithoutExposingXml()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = _ => LyricsJson("<broken", TimedWords, TimedLine);
        Assert.True((await plugin.GetLyricsAsync(LyricsId))!.IsWordSynchronized);
        handler.Catalog = _ => LyricsJson(lines: TimedLine);
        var timed = await plugin.GetLyricsAsync(LyricsId);
        Assert.Equal("Line test", timed!.Text);
        Assert.True(timed.IsSynchronized);
        Assert.False(timed.IsWordSynchronized);
        handler.Catalog = _ => LyricsJson("<tt/>", "<broken", "invalid");
        Assert.Null(await plugin.GetLyricsAsync(LyricsId));
        handler.Catalog = _ => """{"data":[{"type":"songs","id":"123"}]}""";
        Assert.Null(await plugin.GetLyricsAsync(LyricsId));
        handler.LyricsStatus = HttpStatusCode.NotFound;
        Assert.Null(await plugin.GetLyricsAsync(LyricsId));
        handler.LyricsStatus = HttpStatusCode.Forbidden;
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetLyricsAsync(LyricsId));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task LyricsRequireCatalogSongAndCurrentSession()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var count = handler.Paths.Count;
        Assert.Null(await plugin.GetLyricsAsync(LyricsId with { Kind = "library-song-id", Value = "i.1" }));
        Assert.Null(await plugin.GetLyricsAsync(LyricsId with { Value = "123?other" }));
        Assert.Null(await plugin.GetLyricsAsync(LyricsId with { Namespace = "other" }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plugin.GetLyricsAsync(LyricsId, new CancellationToken(true)));
        Assert.Equal(count, handler.Paths.Count);
        handler.Catalog = _ => LyricsJson(lines: TimedLine, songId: "456");
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetLyricsAsync(LyricsId));
        handler.BeforeReply = () => plugin.SignOutAsync();
        handler.Catalog = _ => LyricsJson(lines: TimedLine);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetLyricsAsync(LyricsId));
        count = handler.Paths.Count;
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetLyricsAsync(LyricsId));
        Assert.Equal(count, handler.Paths.Count);
        await plugin.ShutdownAsync(default);
    }
}
