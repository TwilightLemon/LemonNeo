using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Lyrics;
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
        Assert.Equal(Song.Duration, provider.Duration);
        Assert.Equal(["missing", "studio"], provider.Downloads);
        Assert.Single(result.ProviderErrors);
        Assert.False(result.IsManual);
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
            await service.SetSelectionAsync(Song.Id, preview);

            var restarted = Service(new Provider { FailKnown = true }, cache);
            var selected = await restarted.GetLyricsAsync(Song);
            Assert.True(selected.IsManual);
            Assert.Equal("short", selected.Lyrics?.Text);
            Assert.Equal("short", selected.Lyrics?.SourceId?.Value);
            var other = Song with { Id = new("local", "another") };
            Assert.Equal("original", (await restarted.GetLyricsAsync(other)).Lyrics?.Text);

            await restarted.SetSelectionAsync(Song.Id, null);
            var automatic = await restarted.GetLyricsAsync(Song);
            Assert.False(automatic.IsManual);
            Assert.Equal("original", automatic.Lyrics?.Text);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CancellationStopsDirectLookupAndPreview()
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

    private sealed class Provider : IMusicProvider, ILyricsProvider, ILyricsSearchProvider
    {
        public string Id => "lyrics";
        public ProviderDescriptor Descriptor => new("Test lyrics", "");
        public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes => [new("catalog", "song-id")];
        public bool FailKnown { get; init; }
        public bool TitleOnly { get; init; }
        public bool LongerCut { get; init; }
        public string? Query { get; private set; }
        public TimeSpan? Duration { get; private set; }
        public List<string> Downloads { get; } = [];

        public Task<LyricsModel?> GetLyricsAsync(ExternalMusicId musicId, CancellationToken cancellationToken = default) =>
            FailKnown ? throw new IOException("offline") : Task.FromResult<LyricsModel?>(LongerCut
                ? new("longer", Lines: [new("longer", 265000)]) : new("original"));

        public Task<IReadOnlyList<LyricsSearchHit>> SearchLyricsAsync(string keyword, TimeSpan? duration,
            CancellationToken cancellationToken = default)
        {
            Query = keyword;
            Duration = duration;
            if (TitleOnly && keyword != Song.Title) return Task.FromResult<IReadOnlyList<LyricsSearchHit>>([]);
            return Task.FromResult<IReadOnlyList<LyricsSearchHit>>(
                [Hit("short", 142), Hit("missing", 239), Hit("missing", 239), Hit("studio", 240)]);
        }

        private LyricsSearchHit Hit(string value, int seconds)
        {
            var id = new ExternalMusicId("kugou", value, "lyrics-id");
            return new(Song with { Id = new("kugou", value), ExternalIds = [], Duration = TimeSpan.FromSeconds(seconds) },
                id, _ =>
                {
                    Downloads.Add(value);
                    return Task.FromResult<LyricsModel?>(value == "missing" ? null : new(value, SourceId: id));
                });
        }
    }
}
