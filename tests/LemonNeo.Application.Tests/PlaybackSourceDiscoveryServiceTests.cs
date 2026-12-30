using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackSourceDiscoveryServiceTests
{
    [Theory]
    [InlineData("hash-a", "hash-b")]
    [InlineData("shared", "shared")]
    public async Task QualityPreferenceCanLeaveLowCacheAndTryEachRecording(string first, string second)
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-quality-");
        try
        {
            var source = new SourceProvider { PrimaryIdScheme = new("kugou", "audio-hash") };
            var registry = new ProviderRegistry([source]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var cachedId = new ExternalMusicId("netease", "1", "song-id");
            using var writer = cache.Start(cachedId, new HttpPlaybackSource
                { Uri = new("https://example.invalid/low.mp3"), Quality = AudioQuality.Low });
            Assert.NotNull(writer);
            writer.SetExpectedLength(3);
            writer.Write(new byte[] { 1, 2, 3 });
            writer.Complete();
            writer.SetAudioInfo(null);

            var track = new Track
            {
                Id = new("library", "song"), Title = "Song",
                ExternalIdentities =
                [
                    new([cachedId]), new([new("netease", "2", "song-id")]),
                    new([new("qqmusic", "3", "song-id"), new("qqmusic", "a", "song-mid")]),
                    new([new("qqmusic", "4", "song-id"), new("qqmusic", "b", "song-mid")]),
                    new([new("kugou", first, "audio-hash"), new("kugou", "5", "song-id")]),
                    new([new("kugou", second, "audio-hash"), new("kugou", "6", "song-id")])
                ]
            };
            var initial = await discovery.FindAsync(track, new() { PreferCachedResources = true });
            Assert.True(Assert.Single(initial.Candidates).IsCached);
            Assert.Empty(source.Attempts);
            var result = await discovery.FindAsync(track, new(AudioQuality.HiRes));
            var selected = Assert.Single(result.Candidates);
            Assert.Equal(AudioQuality.HiRes, selected.Source.Quality);
            Assert.Equal(track.ExternalIdentities[5], selected.Identity);
            Assert.Equal(track.ExternalIdentities.Skip(4), source.Attempts);
            source.Attempts.Clear();
            var preview = await discovery.FindAsync(track, new(AudioQuality.HiRes, source.Id, selected.SourceId)
                { RequiredIdentity = selected.Identity });
            Assert.Equal(selected.Identity, Assert.Single(preview.Candidates).Identity);
            Assert.Equal(selected.Identity, Assert.Single(source.Attempts));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task OnlinePreloadWaitsForNetworkPermissionAndCanBeCancelledBeforeLookup()
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-preload-");
        try
        {
            var provider = new SourceProvider();
            var registry = new ProviderRegistry([provider]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var track = new Track { Id = new MusicItemId(provider.Id, "song"), Title = "Song" };
            var network = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellation = new CancellationTokenSource();
            var cancelled = discovery.FindAsync(track, cancellationToken: cancellation.Token, allowNetwork: network.Task);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(TimeSpan.FromSeconds(5)));
            var pending = discovery.FindAsync(track, allowNetwork: network.Task);
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, provider.Calls);
            network.SetResult();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(provider.Id, Assert.Single(result.Candidates).ProviderId);
            Assert.Equal(1, provider.Calls);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("throw")]
    [InlineData("timeout")]
    [InlineData("downgrade")]
    [InlineData("expired")]
    public async Task OneProviderCannotBlockAnotherForTheSameId(string outcome)
    {
        var first = new SourceProvider { Id = "a", Resolve = quality => outcome switch
        {
            "throw" => throw new PlaybackSourceUnavailableException("Provider failed"),
            "timeout" => throw new TaskCanceledException("Provider timeout"),
            "downgrade" => Audio(AudioQuality.Low),
            "expired" => Audio(quality) with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
            _ => null
        }};
        var second = new SourceProvider { Id = "b" };
        var track = new Track { Id = new("stream", "42"), Title = "Test" };
        var result = await Discovery(first, second).FindAsync(track);
        Assert.Equal("b", Assert.Single(result.Candidates).ProviderId);
        Assert.Single(first.Attempts);
        Assert.Single(second.Attempts);
    }

    [Fact]
    public async Task DowngradeIsReusedAtItsTierAndPinnedSourceNeverLeaks()
    {
        var first = new SourceProvider { Id = "a", Resolve = _ => Audio(AudioQuality.Lossless) };
        var second = new SourceProvider { Id = "b", Resolve = _ => null };
        var track = new Track { Id = new("stream", "42"), Title = "Test" };
        var discovery = Discovery(first, second);
        var candidate = Assert.Single((await discovery.FindAsync(track)).Candidates);
        Assert.Equal(AudioQuality.Lossless, candidate.Source.Quality);
        Assert.Single(first.Attempts);
        Assert.Single(second.Attempts);
        second.Attempts.Clear();
        var pinned = await discovery.FindAsync(track, new(RequiredSourceProviderId: second.Id));
        Assert.Empty(pinned.Candidates);
        Assert.Single(first.Attempts);
        Assert.Equal(AudioQualities.Descending.Count, second.Calls);
    }

    [Fact]
    public async Task FailedOpenOnlyEliminatesTheExactResourceForThisSearch()
    {
        var link = Audio(AudioQuality.HiRes);
        var refreshed = link with { Headers = new Dictionary<string, string> { ["X-Grant"] = "new" } };
        var provider = new SourceProvider { Resolve = quality => quality == AudioQuality.High ? refreshed : link };
        var track = new Track { Id = new("stream", "42"), Title = "Test" };
        var discovery = Discovery(provider);
        var search = discovery.StartSearch(track, new(), default, null);
        await using var candidates = search.CandidatesAsync(PlaybackSourceDiscoveryService.SearchMode.Playback)
            .GetAsyncEnumerator();
        Assert.True(await candidates.MoveNextAsync());
        search.FailedOpen(candidates.Current.Candidate);
        Assert.True(await candidates.MoveNextAsync());
        Assert.Equal(AudioQuality.High, candidates.Current.Target);
        Assert.Same(refreshed, candidates.Current.Candidate.Source);
        Assert.Equal(3, provider.Calls);
        Assert.Same(link, Assert.Single((await discovery.FindAsync(track)).Candidates).Source);
    }

    [Fact]
    public async Task CancellationDuringProviderCallDoesNotFallThrough()
    {
        using var cancellation = new CancellationTokenSource();
        var first = new SourceProvider { Id = "a", Resolve = _ =>
        {
            cancellation.Cancel();
            return Audio(AudioQuality.HiRes);
        }};
        var second = new SourceProvider { Id = "b" };
        var track = new Track { Id = new("stream", "42"), Title = "Test" };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Discovery(first, second).FindAsync(track, cancellationToken: cancellation.Token));
        Assert.Empty(second.Attempts);
    }

    private static PlaybackSourceDiscoveryService Discovery(params SourceProvider[] providers)
    {
        var registry = new ProviderRegistry(providers);
        var cache = new PlaybackAudioCache(() => Path.GetTempPath(), NullLogger<PlaybackAudioCache>.Instance);
        return new(registry, new MetadataService(registry, new TrackLookupService(registry)), cache);
    }

    private static HttpPlaybackSource Audio(AudioQuality quality) =>
        new() { Uri = new("https://example.invalid/song.flac"), Quality = quality };

    [Fact]
    public async Task FailureDoesNotSuppressAnotherRecordingSharingThePrimaryId()
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-recordings-");
        try
        {
            var source = new SourceProvider
            {
                PrimaryIdScheme = new("stream", "audio-hash"), FailingSongId = "1"
            };
            var registry = new ProviderRegistry([source]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var shared = new ExternalMusicId("stream", "hash", "audio-hash");
            var track = new Track
            {
                Id = new("library", "song"), Title = "Test",
                ExternalIdentities =
                [
                    new([shared, new("stream", "1", "song-id")]),
                    new([shared, new("stream", "2", "song-id")])
                ]
            };

            var result = await discovery.FindAsync(track);
            Assert.Equal(track.ExternalIdentities[1], Assert.Single(result.Candidates).Identity);
            Assert.Equal(track.ExternalIdentities, source.Attempts);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class SourceProvider : IMusicProvider, IPlaybackProvider
    {
        public string Id { get; init; } = "stream";
        public Func<AudioQuality, PlaybackSource?> Resolve { get; init; } = Audio;
        public string? FailingSongId { get; init; }
        public ProviderDescriptor Descriptor => new("Test", "Test playback source");
        public MusicIdScheme PrimaryIdScheme { get; init; } = new("stream", "track-id");
        public List<ExternalMusicIdentity> Attempts { get; } = [];
        public int Calls => Attempts.Count;

        public Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken = default)
        {
            Attempts.Add(identity);
            if (FailingSongId is not null && identity.GetValue("song-id") == FailingSongId)
                throw new ProviderException("Unavailable");
            return Task.FromResult(identity.GetValue("song-id") == "5" ? null : Resolve(quality));
        }
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(false, null, true)]
    [InlineData(true, "stream", true)]
    public async Task CachePreferenceYieldsToAnEligibleLocalFile(bool localExists, string? requiredProvider,
        bool expectCache)
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-playback-");
        try
        {
            var localPath = Path.Combine(directory.FullName, "original.flac");
            if (localExists) await File.WriteAllTextAsync(localPath, "original audio");

            var onlineId = new ExternalMusicId("stream", "song", "track-id");
            var track = new Track
            {
                Id = new MusicItemId("local", "song"),
                Title = "Song",
                ExternalIds = [new ExternalMusicId(MusicIdNamespaces.File, localPath, "path"), onlineId]
            };
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            using var download = cache.Start(onlineId, new HttpPlaybackSource
            {
                Uri = new Uri("https://example.invalid/cached.flac"),
                Quality = AudioQuality.Lossless
            });
            Assert.NotNull(download);
            var audio = "cached audio"u8.ToArray();
            download.SetExpectedLength(audio.Length);
            download.Write(audio);
            download.Complete();
            Assert.Null(await cache.TryGetAsync(onlineId, AudioQuality.Lossless));
            download.SetAudioInfo(null);
            var cached = Assert.IsType<FilePlaybackSource>(await cache.TryGetAsync(onlineId, AudioQuality.Lossless));

            var registry = new ProviderRegistry();
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var request = new PlaybackRequest(RequiredSourceProviderId: requiredProvider) { PreferCachedResources = true };
            if (requiredProvider is not null)
            {
                // Matching the track namespace alone cannot satisfy a provider restriction.
                Assert.Empty((await discovery.FindAsync(track, request, expandMetadata: false)).Candidates);
                registry.Register(new SourceProvider());
            }

            // Local playback and preferred cache hits must finish in the offline preload stage.
            if (!localExists && requiredProvider is null)
            {
                var error = await Assert.ThrowsAsync<Core.Exceptions.PlaybackSourceUnavailableException>(
                    () => discovery.FindAsync(track, request));
                Assert.Contains(localPath, error.Message);
                await Assert.ThrowsAsync<Core.Exceptions.PlaybackSourceUnavailableException>(
                    () => discovery.InspectAsync(track, request));
                track = track with { ExternalIds = [onlineId] };
            }
            var result = await discovery.FindAsync(track, request, allowNetwork: new TaskCompletionSource().Task)
                .WaitAsync(TimeSpan.FromSeconds(5));

            var candidate = Assert.Single(result.Candidates);
            Assert.Equal(expectCache, candidate.IsCached);
            Assert.Equal(expectCache ? cached.Path : localPath, Assert.IsType<FilePlaybackSource>(candidate.Source).Path);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
