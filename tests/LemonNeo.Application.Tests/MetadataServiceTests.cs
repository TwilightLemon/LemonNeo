using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class MetadataServiceTests
{
    [Fact]
    public void WeakRecommendationReplacesSparseFieldsWithoutLinkingPlatformOrChangingFileDuration()
    {
        var original = Song("remote", "1", "Artist - Song", "Singer", 181) with
        {
            Artists = [], ExternalIds = [new("file", "path.mp3", "path")],
            Album = new() { Title = "Old", Id = new("remote", "old") }
        };
        var candidate = Song("netease", "new", "Song", "Artist", 180) with { Album = new() { Title = "New" } };
        var updated = MetadataService.ApplyBatchMetadata(original, candidate);
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(candidate.Title, updated.Title);
        Assert.Equal(candidate.Artists, updated.Artists);
        Assert.Equal(candidate.Album, updated.Album);
        Assert.Equal(original.Duration, updated.Duration);
        Assert.Equal(original.ExternalIds, updated.ExternalIds);
        var remote = original with { ExternalIds = [] };
        Assert.Equal(candidate.Duration, MetadataService.ApplyBatchMetadata(remote, candidate).Duration);
    }

    [Fact]
    public void TitleAndArtistAloneProtectExistingMetadataAndEmptyCandidatesNeverEraseFields()
    {
        var original = Song("local", "file", "Tagged", "Artist", 180) with { Duration = null, Album = null };
        var candidate = Song("netease", "new", "Other", "Other", 181);
        var updated = MetadataService.ApplyBatchMetadata(original, candidate);
        Assert.Equal(original.Title, updated.Title);
        Assert.Same(original.Artists, updated.Artists);
        Assert.Null(updated.Duration);
        var sparse = original with { Artists = [], Album = new() { Title = "Known", Id = new("local", "a") } };
        var empty = candidate with { Title = "", Artists = [], Album = new() { Title = "Known" } };
        var kept = MetadataService.ApplyBatchMetadata(sparse, empty);
        Assert.Equal(sparse.Title, kept.Title);
        Assert.Equal(sparse.Album, kept.Album);
    }

    [Fact]
    public async Task BracketedTitleAndMatchingArtistOutrankTheOriginalPerformersVersion()
    {
        var match = Song("netease", "537637239", "カトラリー（翻自 初音ミク）", "Sawako碎花", 200);
        var other = Song("netease", "1899686964", "カトラリー", "神山羊 / 初音ミク", 200);
        var provider = new Provider("Record") { Candidates = [other, match] };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var original = Song("local", "file", "カトラリー", "Sawako碎花", 200);

        var result = await service.LookupAsync(original, ["netease"], minimumConfidence: 0);

        Assert.Equal(match.Id, result.Matches[0].Track.Id);
        Assert.InRange(result.Matches[0].Confidence, 0.9, 0.99);
        Assert.InRange(result.Matches[1].Confidence, 0.01, 0.79);
    }

    [Fact]
    public async Task BatchLookupSkipsKnownNamespacesAndRetainsEveryReturnedCandidate()
    {
        var weak = Song("netease", "cover", "Song", "Cover artist", 180);
        var best = Song("netease", "studio", "Song", "Artist", 180);
        var provider = new Provider("Album") { Candidates = [weak, best, weak] };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var local = Song("local", "path", "Song", "Artist", 180);
        var known = local with { ExternalIds = [new("NETEASE", "id", "another-kind")] };

        Assert.Empty((await service.LookupMissingAsync(known, ["netease"])).Matches);
        Assert.Empty((await service.LookupMissingAsync(best with { ExternalIds = [] }, ["netease"])).Matches);
        Assert.Equal(0, provider.SearchCount);

        var result = await service.LookupMissingAsync(local, ["local", "netease"]);
        Assert.Equal(1, provider.SearchCount);
        Assert.Equal(3, result.Matches.Count);
        Assert.Same(best, result.Matches[0].Track);
        Assert.True(result.Matches.Last().Confidence < MetadataService.BatchThreshold);
    }

    [Fact]
    public void BatchFillsOnlyBlanksFromGlobalWinnerAndTakesOneIdGroupPerPlatform()
    {
        var original = Song("local", "file", "My title", "My artist", 181) with
        {
            Album = new() { Title = "My album" }
        };
        var winner = Song("qqmusic", "qq", "Other", "Other", 180) with
        {
            Album = new() { Title = "Other", Id = new("qqmusic", "album") },
            ArtworkUri = new Uri("https://example.org/qq"),
            ExternalIds = [new("qqmusic", "qq", "mid"), new("qqmusic", "12", "id"), new("other", "unrelated")]
        };
        var second = Song("netease", "ne", "Other", "Other", 180) with { ArtworkUri = new Uri("https://example.org/ne") };
        var result = new MetadataLookupResult([
            new("n", "netease", second, .80, ""),
            new("n", "netease", second, .79, ""),
            new("q", "qqmusic", winner, .95, ""),
            new("q", "qqmusic", second, .86, "")
        ], new Dictionary<string, string>());

        var metadata = MetadataService.ApplyBatchMetadata(original, winner);
        var updated = MetadataService.AddSelectedIdentities(metadata, [result.Matches[2], result.Matches[0]]);
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(original.Title, updated.Title);
        Assert.Same(original.Artists, updated.Artists);
        Assert.Same(original.Album, updated.Album);
        Assert.Equal(original.Duration, updated.Duration);
        Assert.Equal(winner.ArtworkUri, updated.ArtworkUri);
        Assert.Equal(["file", "qq", "12", "ne"], updated.ExternalIds.Select(id => id.Value));
        Assert.Single(original.ExternalIds);
    }

    [Fact]
    public async Task BatchMatchScoresAllCandidatesBeforeSelectingOne()
    {
        var studio = Song("netease", "studio", "Song", "Artist", 180) with
        {
            Album = new AlbumRef { Title = "Studio record", Id = new MusicItemId("netease", "album-42") }
        };
        var provider = new Provider("Studio record")
        {
            Candidates =
            [
                Song("netease", "live", "Song", "Artist", 181) with { Album = new AlbumRef { Title = "Live in Tokyo" } },
                Song("netease", "cover", "Song", "Different Artist", 180),
                studio
            ]
        };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var original = Song("local", "file", "Ｓｏｎｇ", "artist", 180) with
        {
            Album = new AlbumRef { Title = "Studio record" },
            ExternalIds = []
        };

        var result = await service.LookupMissingAsync(original, ["netease"]);
        var metadata = MetadataService.ApplyBatchMetadata(original, result.Matches[0].Track);
        var updated = MetadataService.AddSelectedIdentities(metadata, [result.Matches[0]]);

        Assert.Equal(studio.Id, result.Matches[0].Track.Id);
        Assert.Equal(studio.Album, updated.Album);
        Assert.Equal("studio", Assert.Single(updated.ExternalIds).Value);
        Assert.Equal(0, provider.LookupCount);
        Assert.True(provider.SearchLimit > 1);
    }

    [Theory]
    [InlineData("Song (Live)", "Artist", 180, null)]
    [InlineData("Song", "Cover Artist", 180, null)]
    [InlineData("Song", "Artist", 240, null)]
    [InlineData("Song", "Artist", 180, "Live in Tokyo")]
    public async Task PlaybackExpansionRejectsDifferentRecordings(string title, string artist, int duration, string? album)
    {
        var candidate = Song("netease", "remote", title, artist, duration) with
        {
            Album = album is null ? null : new AlbumRef { Title = album }
        };
        var provider = new Provider("Record") { Candidates = [candidate] };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var original = Song("local", "file", "Song", "Artist", 180);

        var result = await service.LookupAsync(original, ["netease"], 2, 0.85);

        Assert.Empty(result.Matches);
    }

    [Theory]
    [InlineData("1", "a", true)]
    [InlineData("2", "b", true)]
    [InlineData("1", "b", false)]
    [InlineData("2", "a", false)]
    public async Task OnlyAConsistentRecordingCountsAsAnExactMatch(string id, string mid, bool matches)
    {
        static ExternalMusicIdentity Group(string songId, string songMid) =>
            new([new("netease", songId, "song-id"), new("netease", songMid, "song-mid")]);
        var original = Song("local", "file", "Song", "Artist", 180) with
            { ExternalIdentities = [Group("1", "a"), Group("2", "b")] };
        var candidate = Song("netease", "known", "Song", "Artist", 180) with
            { ExternalIdentities = [Group(id, mid)] };
        var registry = new Registry(new Provider("") { Candidates = [candidate] });
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var result = await service.LookupAsync(original, ["netease"], minimumConfidence: 0);
        Assert.Equal(matches, Assert.Single(result.Matches).Confidence == 1);
    }

    [Fact]
    public async Task KnownPlatformIdTakesPriorityOverDescriptiveMetadata()
    {
        var candidate = Song("netease", "known", "Localized title", "Localized artist", 180);
        var provider = new Provider("Record") { Candidates = [candidate] };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var original = Song("local", "file", "Song", "Artist", 180) with { ExternalIds = candidate.ExternalIds };

        var result = await service.LookupAsync(original, ["netease"]);

        Assert.Equal(1d, Assert.Single(result.Matches).Confidence);
    }

    [Theory]
    [InlineData("アンコール (安可)", "YOASOBI (ヨアソビ)", "アンコール YOASOBI")]
    [InlineData("Song（现场 [Live]）【注】", "Artist (别名)", "Song Artist")]
    [InlineData("(Song)", "Artist", "(Song) Artist")]
    [InlineData("Song", "(G)I-DLE", "Song (G)I-DLE")]
    public void SearchKeywordsRemoveAnnotationsOnlyWhenThereIsTextLeft(string title, string artist, string keyword)
    {
        Assert.Equal(keyword, MetadataService.GetTrackSearchKeyword(Song("local", "a", title, artist, 180)));
    }

    [Theory]
    [InlineData("Song (Live 2019)", "Song (Live 2024)")]
    [InlineData("Song (Alice Remix)", "Song (Bob Remix)")]
    [InlineData("Song (Taylor's Version)", "Song")]
    [InlineData("Song (Korean Ver.)", "Song (Japanese Ver.)")]
    [InlineData("Song (Part II|Explicit)", "Song (Explicit)")]
    [InlineData("Song", "Song (伴奏)")]
    [InlineData("青花瓷", "青花瓷（钢琴版）")]
    [InlineData("青花瓷", "青花瓷（纯音乐）")]
    [InlineData("青花瓷", "青花瓷（DJ版）")]
    [InlineData("青花瓷", "青花瓷 (Live版)")]
    public async Task SimplifyingSearchDoesNotEraseEditionConflicts(string title, string otherTitle)
    {
        var provider = new Provider("") { Candidates = [Song("netease", "id", otherTitle, "Artist", 180)] };
        var registry = new Registry(provider);
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var track = Song("local", "file", title, "Artist", 180);
        Assert.Empty((await service.LookupAsync(track, searchKeyword: "explicit (query)")).Matches);
        Assert.Equal("explicit (query)", provider.Keyword);
    }

    [Theory]
    [InlineData(241, false)]
    [InlineData(239, false)]
    [InlineData(null, true)]
    public async Task ConfirmedReleaseBeatsSparseCandidateForFileOnlyLyrics(int? seconds, bool hasAlbum)
    {
        var album = new AlbumRef { Title = "我很忙" };
        var studio = Song("netease", "studio", "青花瓷", "周杰伦", 239) with { Album = album };
        var sparse = Song("netease", "sparse", "青花瓷", "周杰伦", 241) with
        {
            Album = hasAlbum ? album : null,
            Duration = seconds is { } value ? TimeSpan.FromSeconds(value) : null
        };
        var local = Song("local", "hash", "青花瓷", "周杰伦", 239) with
        {
            Album = album, Duration = TimeSpan.FromMilliseconds(239360),
            ExternalIds = [new("file", "青花瓷.flac", "path")]
        };
        // Return the incomplete result first so search order cannot break the tie.
        var provider = new Provider("") { Candidates = [sparse, studio] };
        var registry = new Registry(provider);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        var matches = (await metadata.LookupAsync(local)).Matches;
        Assert.Equal(studio.Id, matches[0].Track.Id);
        Assert.True(matches[0].Confidence > matches[1].Confidence);

        var result = await new LyricsService(registry, metadata).GetLyricsAsync(local);
        Assert.Equal("studio", result.Lyrics?.Text);
        Assert.Equal(1, provider.LyricCount);
    }

    [Fact]
    public async Task LocalLyricsSelectExactReleaseAndDoNotSearchForBetterKnownLyrics()
    {
        var deluxe = Song("netease", "deluxe", "Song", "Artist", 180) with { Album = new() { Title = "Album (Deluxe)" } };
        var studio = Song("netease", "studio", "Song", "Artist", 180) with { Album = new() { Title = "Album" } };
        var provider = new Provider("") { Candidates = [deluxe, studio] };
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("local", "hash", "Song", "Artist (别名)", 180) with
        {
            ExternalIds = [new("file", "song.flac", "path")], Album = studio.Album
        };
        var result = await lyrics.GetLyricsAsync(track);
        Assert.Equal("studio", result.Lyrics?.Text);
        Assert.Single(track.ExternalIds);
        Assert.Equal("Song Artist", provider.Keyword);
        provider.NoLyrics = true;
        Assert.Null((await lyrics.GetLyricsAsync(studio)).Lyrics);
        Assert.Equal(1, provider.SearchCount);
    }

    [Theory]
    [InlineData(180, "one")]
    [InlineData(183, "two")]
    public async Task CloseMatchesUseHighestScoreThenProviderOrder(int firstDuration, string expected)
    {
        var provider = new Provider("") { Candidates =
            [Song("netease", "one", "Song", "Artist", firstDuration), Song("netease", "two", "Song", "Artist", 180)] };
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("local", "hash", "Song", "Artist", 180);
        Assert.Equal(expected, (await lyrics.GetLyricsAsync(track)).Lyrics?.Text);
        Assert.Equal(1, provider.LyricCount);
    }

    [Theory]
    [InlineData("周杰伦 - 青花瓷")]
    [InlineData("青花瓷 - 周杰伦")]
    [InlineData("周杰伦_青花瓷")]
    [InlineData("01. 周杰伦 - 青花瓷 [FLAC]")]
    [InlineData("周杰伦-青花瓷")]
    public async Task CombinedTitleCanMatchWithoutModifyingImportedFields(string stem)
    {
        var local = Song("local", "file", stem, "", 239) with
        {
            Artists = [], ExternalIds = [new("file", stem + ".flac", "path")]
        };
        var provider = new Provider("")
        {
            Candidates = [Song("netease", "live", "青花瓷 (Live)", "周杰伦", 239),
                Song("netease", "studio", "青花瓷", "周杰伦", 240),
                Song("netease", "cover", "青花瓷", "其他歌手", 239)]
        };
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        Assert.Equal("studio", (await lyrics.GetLyricsAsync(local)).Lyrics?.Text);
        Assert.Equal(stem, provider.Keyword);
        var results = await lyrics.SearchAsync(local);
        Assert.Equal("studio", Assert.Single(results.Matches, m => m.Confidence >= .80).Id.Value);
        Assert.Equal(stem, local.Title);
        Assert.Empty(local.Artists);
        Assert.Single(local.ExternalIds);
    }

    [Theory]
    [InlineData("Song", null, null, .7725)]
    [InlineData("Song", null, 180, .8425)]
    [InlineData("Song", "Artist", null, .9125)]
    [InlineData("Artist - Song", null, null, .9125)]
    [InlineData("Artist - Song", "Artist", 180, .9825)]
    [InlineData("Artist - Song", null, 180, .9825)]
    public async Task ConfidenceUsesAvailableEvidenceOnce(string title, string? artist, int? seconds, double expected)
    {
        var track = Song("other", "id", title, artist ?? "", 180) with
        {
            Artists = artist is null ? [] : [new() { Name = artist }],
            Duration = seconds.HasValue ? TimeSpan.FromSeconds(seconds.Value) : null
        };
        var registry = new Registry(new Provider(""));
        var service = new MetadataService(registry, new TrackLookupService(registry));
        var result = await service.LookupAsync(track, minimumConfidence: 0);
        Assert.Equal(expected, Assert.Single(result.Matches).Confidence, 6);
    }

    [Theory]
    [InlineData("Song", null, null)]
    [InlineData("Artist - Song", "Other", 180)]
    [InlineData("Artist - Song", null, 186)]
    [InlineData("Artist - Song (Live)", null, 180)]
    [InlineData("ArtistSong", null, 180)]
    public async Task InsufficientOrContradictoryEvidenceStaysManual(string title, string? artist, int? seconds)
    {
        var track = Song("other", "id", title, "", 180) with
        {
            Artists = artist is null ? [] : [new() { Name = artist }],
            Duration = seconds.HasValue ? TimeSpan.FromSeconds(seconds.Value) : null
        };
        var provider = new Provider("");
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        Assert.Null((await lyrics.GetLyricsAsync(track)).Lyrics);
        Assert.Equal(0, provider.LyricCount);
    }

    [Fact]
    public async Task BothAutomaticLookupsAcceptTitleAndDurationBetweenPointEightAndPointNine()
    {
        var provider = new Provider("") { Candidates = [Song("netease", "mid", "Song", "Artist", 180) with
        {
            ExternalIds = [new("netease", "numeric", "song-id"), new("netease", "mid", "song-mid")]
        }] };
        var registry = new ProviderRegistry([provider, new StreamProvider()]);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        var cache = new PlaybackAudioCache(() => Path.GetTempPath(), NullLogger<PlaybackAudioCache>.Instance);
        var discovery = new PlaybackSourceDiscoveryService(registry, metadata, cache);
        var track = Song("other", "id", "Song", "", 180) with { Artists = [], ExternalIds = [] };
        Assert.Equal("mid", Assert.Single((await discovery.FindAsync(track)).Candidates).SourceId.Value);
        Assert.Equal("numeric", (await new LyricsService(registry, metadata).GetLyricsAsync(track)).Lyrics?.Text);
    }

    [Fact]
    public async Task FailedLyricSourceDoesNotBlockFilenameSearchOrManualCatalogueResults()
    {
        var local = Song("local", "file", "青花瓷", "", 239) with
        {
            Artists = [], ExternalIds = [new("file", "周杰伦 - 青花瓷.flac", "path")]
        };
        var provider = new Provider("") { Candidates = [Song("netease", "studio", "青花瓷", "周杰伦", 239)] };
        var registry = new ProviderRegistry([provider, new UnavailableCatalogue()]);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var automatic = await lyrics.GetLyricsAsync(local);
        Assert.Equal("studio", automatic.Lyrics?.Text);
        Assert.Equal("周杰伦 - 青花瓷", provider.Keyword);
        Assert.Contains("metadata/offline/netease", automatic.ProviderErrors.Keys);
        var results = await lyrics.SearchAsync(local);
        Assert.Contains("offline/netease", results.ProviderErrors.Keys);
        Assert.Equal("studio", Assert.Single(results.Matches).Id.Value);
    }

    [Fact]
    public async Task LyricsTryNextReliableEditionWithoutPickingLiveRecordings()
    {
        var studio = Song("netease", "studio", "青花瓷", "周杰伦", 239);
        var provider = new Provider("")
        {
            EmptyLyricsId = "missing",
            Candidates = [Song("netease", "live", "青花瓷 (Live)", "周杰伦", 239),
                Song("netease", "missing", "青花瓷", "周杰伦", 239), studio with { Duration = TimeSpan.FromSeconds(240) }]
        };
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var local = Song("local", "file", "青花瓷", "周杰伦", 239);
        Assert.Equal("studio", (await lyrics.GetLyricsAsync(local)).Lyrics?.Text);
        Assert.Equal(2, provider.LyricCount);
        Assert.Equal(1, provider.SearchCount);
    }

    [Fact]
    public async Task ManualLyricsSearchKeepsAlternativeReleasesAndOnlyFetchesTheSelectedId()
    {
        var studio = Song("netease", "studio", "Song", "Artist", 180);
        var live = Song("netease", "live", "Song (Live)", "Artist", 230);
        var provider = new Provider("") { Candidates = [live, studio, live,
            Song("netease", "other", "Song", "Artist", 181) with { ExternalIds = [new("other", "1", "song-id")] }] };
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var result = await lyrics.SearchAsync(studio, "  Song (live)  ");
        Assert.Equal("Song (live)", provider.Keyword);
        Assert.Equal(["studio", "live"], result.Matches.Select(m => m.Id.Value));
        Assert.Equal(0, provider.LyricCount);
        Assert.Equal("live", (await lyrics.PreviewAsync(result.Matches[1])).Lyrics?.Text);
        Assert.Equal(1, provider.LyricCount);
        Assert.Equal("studio", (await lyrics.GetLyricsAsync(studio)).Lyrics?.Text);
    }

    [Fact]
    public async Task CuratedListsAllowIndependentLyricsSearch()
    {
        var provider = new Provider("");
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("local", "hash", "Song", "Artist", 180);
        var curated = track with { ExternalIds =
            [new("file", "song.flac", "path"), new("custom", "key", "other")] };
        var before = curated.ExternalIdentities;
        Assert.Equal("song-123", (await lyrics.GetLyricsAsync(curated)).Lyrics?.Text);
        Assert.Equal(1, provider.SearchCount);
        Assert.Equal(1, provider.LyricCount);
        Assert.Same(before, curated.ExternalIdentities);
    }

    [Theory]
    [InlineData(false, 0, "qqmusic")]
    [InlineData(true, 1, "netease")]
    public async Task DeferredCatalogueOnlyRunsAfterPrimaryLyricsFail(bool empty, int deferredCalls, string winner)
    {
        var deferred = new Provider("");
        var primary = new Provider("", "qqmusic") { NoLyrics = empty };
        var registry = new Registry(deferred, primary);
        var service = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var local = Song("file", "path", "Song", "Artist", 180);
        var result = await service.GetLyricsAsync(local);
        Assert.Equal(winner, result.ResolvedId?.Namespace, ignoreCase: true);
        Assert.Equal(1, primary.LyricCount);
        Assert.Equal(deferredCalls, deferred.SearchCount);

        // Explicit search always includes both catalogues, regardless of the automatic winner.
        Assert.Equal(2, (await service.SearchAsync(local)).Matches.Count);
        Assert.Equal(deferredCalls + 1, deferred.SearchCount);
    }

    [Fact]
    public async Task KnownNeteaseIdIsResolvedWithoutSearchingOtherCatalogues()
    {
        var deferred = new Provider("");
        var primary = new Provider("", "qqmusic");
        var registry = new Registry(deferred, primary);
        var service = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("netease", "existing", "Song", "Artist", 180);
        Assert.Equal("existing", (await service.GetLyricsAsync(track)).Lyrics?.Text);
        Assert.Equal(0, primary.SearchCount + deferred.SearchCount);
    }

    [Fact]
    public async Task ExactIdCompletionWithoutLyricsFallsThroughToOtherCatalogues()
    {
        var known = new Provider("") { NoLyrics = true };
        var other = new Provider("", "qqmusic");
        var registry = new Registry(known, other);
        var service = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("file", "path", "Song", "Artist", 180) with
        {
            ExternalIds = [new("file", "song.flac", "path"), new("netease", "song-123", "song-mid")]
        };
        var result = await service.GetLyricsAsync(track);
        Assert.Equal("qqmusic", result.ResolvedId?.Namespace, ignoreCase: true);
        Assert.Equal(1, known.LookupCount);
        Assert.Equal(1, known.LyricCount);
        Assert.Equal(1, other.SearchCount);
    }

    [Fact]
    public async Task ExactLookupCompletesKnownMidWithoutCrossPlatformSearch()
    {
        var provider = new Provider("");
        var registry = new Registry(provider);
        var lyrics = new LyricsService(registry, new MetadataService(registry, new TrackLookupService(registry)));
        var track = Song("local", "hash", "Song", "Artist", 180) with
        {
            ExternalIds = [new("file", "song.flac", "path"), new("netease", "song-123", "SONG-MID")]
        };
        Assert.Equal("numeric", (await lyrics.GetLyricsAsync(track)).Lyrics?.Text);
        Assert.Equal(1, provider.LookupCount);
        Assert.Equal(0, provider.SearchCount);
    }

    [Fact]
    public async Task PlaybackAndInspectionChooseSameSourceAndKeepItsSiblingIds()
    {
        var provider = new Provider("") { Candidates = [Song("netease", "mid", "Song", "Artist", 180) with
        {
            ExternalIds = [new("netease", "numeric", "song-id"), new("netease", "mid", "song-mid"),
                new("unrelated", "untrusted", "song-id")]
        }] };
        var stream = new StreamProvider();
        var registry = new ProviderRegistry([provider, stream]);
        var cache = new PlaybackAudioCache(() => Path.GetTempPath(), NullLogger<PlaybackAudioCache>.Instance);
        var discovery = new PlaybackSourceDiscoveryService(registry,
            new MetadataService(registry, new TrackLookupService(registry)), cache);
        var track = Song("local", "hash", "Song", "Artist", 180) with { ExternalIds = [] };
        var result = await discovery.FindAsync(track);
        var preview = await discovery.InspectAsync(track);
        Assert.Equal("mid", Assert.Single(result.Candidates).SourceId.Value);
        Assert.Equal(result.Candidates[0].SourceId, Assert.Single(preview.Candidates).SourceId);
        Assert.Equal(track.Id, result.UpdatedTrack!.Id);
        Assert.Equal(["numeric", "mid"], result.UpdatedTrack.ExternalIds.Select(id => id.Value));
        Assert.Equal(["numeric", "mid"], stream.LastIdentity!.Ids.Select(id => id.Value));
        Assert.Empty(track.ExternalIds);
        Assert.Equal(2, provider.SearchCount);
        Assert.Equal("numeric", (await new LyricsService(registry,
            new MetadataService(registry, new TrackLookupService(registry))).GetLyricsAsync(result.UpdatedTrack)).Lyrics?.Text);
        Assert.Equal(2, provider.SearchCount);
    }

    [Fact]
    public async Task ExpansionCommitsOnlyTheSuccessfulGroupForASharedPrimaryId()
    {
        var first = new ExternalMusicIdentity([new("netease", "mid", "song-mid"), new("netease", "bad", "song-id")]);
        var second = new ExternalMusicIdentity([new("netease", "mid", "song-mid"), new("netease", "good", "song-id")]);
        var provider = new Provider("") { Candidates = [Song("netease", "mid", "Song", "Artist", 180) with
            { ExternalIdentities = [first, second] }] };
        var stream = new StreamProvider();
        var registry = new ProviderRegistry([provider, stream]);
        var cache = new PlaybackAudioCache(() => Path.GetTempPath(), NullLogger<PlaybackAudioCache>.Instance);
        var discovery = new PlaybackSourceDiscoveryService(registry,
            new MetadataService(registry, new TrackLookupService(registry)), cache);
        var track = Song("local", "hash", "Song", "Artist", 180) with { ExternalIdentities = [] };
        var result = await discovery.FindAsync(track);
        Assert.Equal(second, Assert.Single(result.Candidates).Identity);
        Assert.Equal(second, Assert.Single(result.UpdatedTrack!.ExternalIdentities));
        Assert.Empty(track.ExternalIdentities);
    }

    private sealed class UnavailableCatalogue : IMusicProvider, ISearchProvider, ICatalogProvider
    {
        public string Id => "offline";
        public ProviderDescriptor Descriptor => new("Offline", "");
        public IReadOnlyCollection<string> SearchNamespaces => ["netease"];
        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken token = default) =>
            throw new HttpRequestException("Unavailable");
        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StreamProvider : IMusicProvider, IPlaybackProvider
    {
        public string Id => "stream";
        public ProviderDescriptor Descriptor => new("Stream", "");
        public MusicIdScheme PrimaryIdScheme { get; } = new("netease", "song-mid");
        public ExternalMusicIdentity? LastIdentity { get; private set; }

        public Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken = default)
        {
            LastIdentity = identity;
            if (identity.GetValue("song-id") == "bad") return Task.FromResult<PlaybackSource?>(null);
            return Task.FromResult<PlaybackSource?>(new HttpPlaybackSource
                { Uri = new("https://example.invalid/song"), Quality = AudioQuality.High });
        }
    }

    private static Track Song(string provider, string id, string title, string artist, int seconds) => new()
    {
        Id = new MusicItemId(provider, id),
        Title = title,
        Artists = [new ArtistRef { Name = artist }],
        Duration = TimeSpan.FromSeconds(seconds),
        ExternalIds = [new ExternalMusicId(provider, id, "song-id")]
    };

    private sealed class Registry(params Provider[] providers) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers { get; } = providers;
        public IMusicProvider? Get(string providerId) => Providers.FirstOrDefault(p => p.Id == providerId);
    }

    private sealed class Provider(string lookupAlbumTitle, string ns = "netease")
        : IMusicProvider, ISearchProvider, ITrackLookupProvider, ICatalogProvider, ILyricsProvider
    {
        public string Id => ns;
        public ProviderDescriptor Descriptor { get; } = new("Test source", "");
        public IReadOnlyCollection<string> SearchNamespaces => [Id];
        public int SearchCount { get; private set; }
        public int LyricCount { get; private set; }
        public bool NoLyrics { get; set; }
        public string? EmptyLyricsId { get; init; }
        public string? Keyword { get; private set; }
        public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes => [new(Id, "song-id")];
        public Task<Core.Lyrics.Lyrics?> GetLyricsAsync(ExternalMusicId id, CancellationToken cancellationToken = default)
        {
            LyricCount++;
            return Task.FromResult<Core.Lyrics.Lyrics?>(NoLyrics || id.Value == EmptyLyricsId ? null : new(id.Value));
        }

        public int LookupCount { get; private set; }
        public int SearchLimit { get; private set; }
        public IReadOnlyList<Track>? Candidates { get; init; }

        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Id, request.SourceNamespace);
            SearchLimit = request.Limit;
            Keyword = request.Keyword;
            SearchCount++;
            IReadOnlyList<Track> candidates = Candidates ??
                [Song(Id, "song-123", "Song", "Artist", 180) with { Album = new AlbumRef { Title = "Matched album" } }];
            return Task.FromResult(new SearchResult(Id, candidates.Take(request.Limit).ToArray()));
        }

        public Task<Track?> GetTrackAsync(string trackId, CancellationToken cancellationToken = default)
        {
            Assert.Equal("song-123", trackId);
            LookupCount++;
            return Task.FromResult<Track?>(new Track
            {
                Id = new MusicItemId(Id, trackId),
                Title = "Song",
                ExternalIds = [new("netease", trackId, "song-mid"), new("netease", "numeric", "song-id")],
                Album = new AlbumRef { Title = lookupAlbumTitle, Id = new MusicItemId(Id, "album-42") }
            });
        }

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
