using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using LemonNeo.Core.Lyrics;
using LemonNeo.Application.Providers;
using LyricsModel = LemonNeo.Core.Lyrics.Lyrics;
using LemonNeo.Core.Music;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class LyricsSearchTests
{
    private static readonly Track Song = new()
    {
        Id = new("catalog", "song"),
        ExternalIds = [new("catalog", "123", "song-id")],
        Title = "青花瓷",
        Artists = [new() { Name = "周杰伦" }],
        Duration = TimeSpan.FromMilliseconds(239360)
    };

    private static LyricsService Service(Provider provider, LyricsCache? cache = null)
    {
        var registry = new ProviderRegistry([provider]);
        return new(registry, new MetadataService(registry, new TrackLookupService(registry)), cache);
    }

    [Fact]
    public async Task KnownIdFailureFallsBackByDurationAndSkipsUnavailableAndDuplicateEditions()
    {
        var provider = new Provider { FailKnown = true };
        var service = Service(provider);
        var result = await service.GetLyricsAsync(Song);
        Assert.Equal("studio", result.Lyrics?.Text);
        Assert.Equal("青花瓷 周杰伦", provider.Query);
        Assert.Equal(["missing", "studio"], provider.Downloads);
        Assert.Single(result.ProviderErrors);
    }

    [Fact]
    public async Task TitleOnlyRetryKeepsOriginalArtistDurationAndEditionChecks()
    {
        var provider = new Provider { TitleOnly = true };
        var service = Service(provider);
        var local = Song with { Id = new("local", "file"), ExternalIds = [] };
        Assert.Equal("studio", (await service.GetLyricsAsync(local)).Lyrics?.Text);
        Assert.Equal("青花瓷", provider.Query);
        Assert.Equal(["missing", "studio"], provider.Downloads);
        provider.Downloads.Clear();
        Assert.Null((await service.GetLyricsAsync(local with { Artists = [new() { Name = "其他歌手" }] })).Lyrics);
        Assert.Empty(provider.Downloads);
    }

    [Fact]
    public async Task AutomaticMatchingRejectsOutOfRangeLinesWhileManualPreviewKeepsThem()
    {
        var provider = new Provider { LongerCut = true };
        var service = Service(provider);
        Assert.Equal("studio", (await service.GetLyricsAsync(Song)).Lyrics?.Text);
        var exact = new LyricsMatch(Song, Song.ExternalIds.Single(), 1);
        Assert.Equal("longer", (await service.PreviewAsync(exact)).Lyrics?.Text);
    }

    [Fact]
    public async Task LowConfidenceResultsRemainManualAndDoNotTriggerDownloads()
    {
        var provider = new Provider { FailKnown = true };
        var service = Service(provider);
        var live = Song with { Title = "青花瓷 (Live)" };
        Assert.Null((await service.GetLyricsAsync(live)).Lyrics);
        var result = await service.SearchAsync(live, "青花瓷 (Live)");
        Assert.Equal("青花瓷 (Live)", provider.Query);
        Assert.Equal(3, result.Matches.Count);
        Assert.All(result.Matches, match => Assert.True(match.Confidence < .90));
        Assert.Empty(provider.Downloads);
    }

    [Fact]
    public async Task CachedSimultaneousVoicesKeepTheirTranslationsAndBackgroundTiming()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new LyricsCache(() => folder.FullName, NullLogger<LyricsCache>.Instance);
            var id = new ExternalMusicId("test", "duet", "song-id");
            var left = new LyricsLine("One", 1000, 2600) { Alignment = LyricsLineAlignment.Left };
            var right = new LyricsLine("Two", 1000, 3200, BackgroundLine:
                new LyricsLine("Echo", Words: [new("Echo", 1800, 3100)])) { Alignment = LyricsLineAlignment.Right };
            var lyrics = new LyricsModel("One\nTwo", Lines: [left, right], TranslationLines:
                [right with { Text = "乙", BackgroundLine = null }, left with { Text = "甲" }]);
            await cache.StoreAsync(id, lyrics);
            var saved = await cache.TryGetAsync(id, default);
            var rows = LyricsDocument.Create(saved!.Lyrics!);
            Assert.Equal("甲", Assert.Single(rows[0].Translation).Text);
            Assert.Equal("乙", Assert.Single(rows[1].Translation).Text);
            Assert.Equal(LyricsLineAlignment.Right, rows[1].Main.Alignment);
            Assert.Equal(1800, rows[1].Main.BackgroundLine?.EffectiveStartTimeMs);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task SelectionSurvivesRestartWithoutChangingOtherTracksOrSharedPlatformCache()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new LyricsCache(() => folder.FullName, NullLogger<LyricsCache>.Instance);
            var provider = new Provider();
            var service = Service(provider, cache);
            Assert.Equal("original", (await service.GetLyricsAsync(Song)).Lyrics?.Text);
            Assert.Null(provider.Query);
            var match = (await service.SearchAsync(Song)).Matches.Single(m => m.Id.Value == "short");
            var preview = await service.PreviewAsync(match);
            Assert.Equal("short", preview.Lyrics?.Text);
            Assert.Equal("original", (await service.GetLyricsAsync(Song)).Lyrics?.Text);
            var chosen = Song with
            {
                PreferredLyricsId = match.Id
            };

            var restarted = Service(new Provider { FailKnown = true }, cache);
            var selected = await restarted.GetLyricsAsync(chosen);
            Assert.Equal("short", selected.Lyrics?.Text);
            Assert.Equal("short", selected.Lyrics?.SourceId?.Value);
            var other = Song with { Id = new("local", "another") };
            Assert.Equal("original", (await restarted.GetLyricsAsync(other)).Lyrics?.Text);

            var automatic = await restarted.GetLyricsAsync(Song);
            Assert.Equal("original", automatic.Lyrics?.Text);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CancellationStopsCatalogueLookupAndPreview()
    {
        var provider = new Provider();
        var service = Service(provider);
        var match = (await service.SearchAsync(Song)).Matches[0];
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SearchAsync(Song, "other", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PreviewAsync(match, token));
        Assert.Equal("青花瓷 周杰伦", provider.Query);
        Assert.Empty(provider.Downloads);
    }

    [Fact]
    public async Task UnavailablePreferenceFallsBackOnceAndRecoversWithoutChangingTheChoice()
    {
        var preferred = Song.ExternalIds[0];
        var song = Song with
        {
            ExternalIds = [preferred, new("kugou", "backup", "audio-hash")],
            PreferredLyricsId = preferred with { Namespace = "CATALOG" }
        };
        var provider = new Provider { FailKnown = true };
        var fallback = await Service(provider).GetLyricsAsync(song);
        Assert.Equal("backup", fallback.ResolvedId?.Value);
        Assert.Equal(1, provider.KnownRequests);
        Assert.Null(provider.Query);
        var recovered = await Service(new Provider()).GetLyricsAsync(song);
        Assert.Equal("original", recovered.Lyrics?.Text);
    }

    [Fact]
    public async Task SourcesComeFromKnownIdsAndCacheEvictionDoesNotLoseThePreferredId()
    {
        var provider = new Provider();
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new LyricsCache(() => folder.FullName, NullLogger<LyricsCache>.Instance);
            var service = Service(provider, cache);
            var id = new ExternalMusicId("kugou", "chosen", "audio-hash");
            var song = Song with
            {
                ExternalIds = [Song.ExternalIds[0], new("kugou", "unrelated", "song-id")],
                PreferredLyricsId = id
            };
            Assert.Equal(["123", "chosen"], service.GetSources(song).Select(s => s.Id.Value));
            Assert.Null(provider.Query);
            Assert.Empty(provider.Downloads);
            Assert.Equal("chosen", (await service.GetLyricsAsync(song)).ResolvedId?.Value);
            Assert.Equal("chosen", (await service.GetLyricsAsync(song)).ResolvedId?.Value);
            Assert.Single(provider.Downloads);
            Assert.False(Directory.Exists(Path.Combine(cache.DirectoryPath, "Selections")));
            Directory.Delete(cache.DirectoryPath, recursive: true);
            Assert.Equal("chosen", (await service.GetLyricsAsync(song)).Lyrics?.Text);
            Assert.Equal(["chosen", "chosen"], provider.Downloads);
            Assert.Equal(0, provider.KnownRequests);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ExportUsesTheChosenLyricsWithoutChangingTheAudioSource()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(root.FullName, "original.wav");
            await File.WriteAllBytesAsync(file, PlaybackResolverTests.CreateWave(bitsPerSample: 8));
            var id = new ExternalMusicId("kugou", "chosen", "audio-hash");
            var track = Song with
            {
                ExternalIds = [new("file", file, "path"), Song.ExternalIds.Single(), id],
                PreferredLyricsId = id
            };
            var provider = new Provider();
            var registry = new ProviderRegistry([provider]);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)),
                new PlaybackAudioCache(() => root.FullName, NullLogger<PlaybackAudioCache>.Instance));
            using var client = new HttpClient();
            await using var images = new ImageCache(() => root.FullName, client, NullLogger<ImageCache>.Instance);
            var exporter = new TrackExportService(discovery, Service(provider), images, client);
            var output = Path.Combine(root.FullName, "export");
            var result = await exporter.ExportAsync(track, output, AudioQuality.High, true, false);
            Assert.False(result.LyricsMissing);
            Assert.Equal("chosen", (await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(output, "*.lrc")))).Trim());
            Assert.Equal(await File.ReadAllBytesAsync(file),
                await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(output, "*.wav"))));
            Assert.Equal(0, provider.KnownRequests);
        }
        finally { root.Delete(true); }
    }

    private sealed class Provider : IMusicProvider, ILyricsProvider, ISearchProvider, ICatalogProvider
    {
        public string Id => "lyrics";
        public ProviderDescriptor Descriptor => new("Test lyrics", "");
        public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes =>
            [new("catalog", "song-id"), new("kugou", "audio-hash")];
        public IReadOnlyCollection<string> SearchNamespaces => ["kugou"];
        public int KnownRequests { get; private set; }
        public bool FailKnown { get; init; }
        public bool TitleOnly { get; init; }
        public bool LongerCut { get; init; }
        public string? Query { get; private set; }
        public List<string> Downloads { get; } = [];

        public Task<LyricsModel?> GetLyricsAsync(ExternalMusicId id, CancellationToken token = default)
        {
            if (id.Value == "123")
            {
                KnownRequests++;
                return FailKnown ? throw new IOException("offline") : Task.FromResult<LyricsModel?>(LongerCut
                    ? new("longer", Lines: [new("longer", 265000)]) : new("original"));
            }
            Downloads.Add(id.Value);
            return Task.FromResult<LyricsModel?>(id.Value == "missing" ? null : new(id.Value, SourceId: id));
        }

        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken token = default)
        {
            Query = request.Keyword;
            return Task.FromResult(new SearchResult(Id, TitleOnly && Query != Song.Title ? [] :
                [Hit("short", 142), Hit("missing", 239), Hit("missing", 239), Hit("studio", 240)]));
        }

        private static Track Hit(string value, int seconds) => Song with
        {
            Id = new("kugou", value), ExternalIds = [new("kugou", value, "audio-hash")],
            Duration = TimeSpan.FromSeconds(seconds)
        };

        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
