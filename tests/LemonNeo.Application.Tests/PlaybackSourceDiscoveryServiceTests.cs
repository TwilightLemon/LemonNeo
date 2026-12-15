using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackSourceDiscoveryServiceTests
{
    [Theory]
    [InlineData(AudioQuality.High, AudioQuality.High, true)]
    [InlineData(AudioQuality.High, AudioQuality.Low, false)]
    [InlineData(AudioQuality.Low, AudioQuality.High, false)]
    [InlineData(AudioQuality.Lossless, null, false)]
    public async Task ManualQualitySwitchChecksOnlyTheRequestedSourceAndTier(
        AudioQuality requested, AudioQuality? actual, bool available)
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-quality-");
        try
        {
            var source = new SourceProvider { Quality = actual };
            var registry = new ProviderRegistry([source]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var id = new ExternalMusicId(source.Id, "recording", "track-id");
            var track = new Track
            {
                Id = new MusicItemId("library", "song"), Title = "Song",
                ExternalIds = [new ExternalMusicId(source.Id, "other", "track-id"), id]
            };
            var request = new PlaybackRequest(requested, source.Id, id) { RequireExactQuality = true };
            var result = await discovery.FindAsync(track, request);
            Assert.Equal(1, source.Calls);
            Assert.Same(track, source.LastTrack);
            Assert.Equal(requested, source.LastRequest?.Quality);
            Assert.Equal(id.Value, source.LastId?.RemoteId);
            Assert.Equal(available, result.Candidates.Count == 1);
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

    private sealed class SourceProvider : IMusicProvider, IPlaybackProvider
    {
        public string Id => "stream";
        public ProviderDescriptor Descriptor => new("Test", "Test playback source");
        public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes => [];
        public int Calls { get; private set; }
        public AudioQuality? Quality { get; init; } = AudioQuality.HiRes;
        public PlaybackRequest? LastRequest { get; private set; }
        public MusicItemId? LastId { get; private set; }
        public Track? LastTrack { get; private set; }

        public Task<PlaybackSource?> ResolveTrackPlaybackAsync(MusicItemId trackId, Track track, PlaybackRequest request,
            CancellationToken cancellationToken = default)
        {
            LastTrack = track;
            return ResolvePlaybackAsync(trackId, request, cancellationToken);
        }

        public Task<PlaybackSource?> ResolvePlaybackAsync(MusicItemId trackId, PlaybackRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            LastId = trackId;
            if (Quality is null) return Task.FromResult<PlaybackSource?>(null);
            return Task.FromResult<PlaybackSource?>(new HttpPlaybackSource
            {
                Uri = new Uri("https://example.invalid/song.flac"),
                Quality = Quality
            });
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
