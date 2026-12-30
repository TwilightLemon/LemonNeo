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

    [Fact]
    public async Task SignedOutSourceExplainsFailureOnlyWhenNoOtherSourceCanPlay()
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-login-");
        try
        {
            var source = new SourceProvider { SignedOutAccountId = "kugou", PrimaryIdScheme = new("kugou", "audio-hash") };
            var registry = new ProviderRegistry([source]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var id = new ExternalMusicId("kugou", "abc", "audio-hash");
            var track = new Track { Id = new("kugou", "42"), Title = "Test", ExternalIds = [id] };
            Assert.Equal("kugou", (await discovery.FindAsync(track)).SignedOutAccountId);
            var unrelated = track with { Id = new("library", "42") };
            Assert.Null((await discovery.FindAsync(unrelated)).SignedOutAccountId);
            var file = Path.Combine(directory.FullName, "cached.flac");
            await File.WriteAllTextAsync(file, "test");
            var local = track with { ExternalIds = [id, new(MusicIdNamespaces.File, file, "path")] };
            var result = await discovery.FindAsync(local);
            Assert.Null(result.SignedOutAccountId);
            Assert.Single(result.Candidates);
            Assert.Empty(source.Attempts);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignedInAccountOwnsDowngradeAndDenialBeforeGenericProvider(bool denied)
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-access-");
        try
        {
            var fallback = new SourceProvider { Id = "a-generic" };
            var account = new SourceProvider { Id = "stream", ManagesAccountAccess = true, Denied = denied };
            var registry = new ProviderRegistry([fallback, account]);
            var cache = new PlaybackAudioCache(() => directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
            var discovery = new PlaybackSourceDiscoveryService(registry,
                new MetadataService(registry, new TrackLookupService(registry)), cache);
            var result = await discovery.FindAsync(new Track { Id = new("stream", "42"), Title = "Test" });
            Assert.Single(account.Attempts);
            Assert.Empty(fallback.Attempts);
            if (denied)
            {
                Assert.Empty(result.Candidates);
                Assert.Equal(PlaybackIssue.Membership, result.AccessFailure?.Issue);
                Assert.False(result.MetadataExpanded);
            }
            else Assert.Equal(AudioQuality.Low, Assert.Single(result.Candidates).Source.Quality);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task AccountDenialIsScopedToTheRequestedRecording()
    {
        var directory = Directory.CreateTempSubdirectory("LemonNeo-recordings-");
        try
        {
            var source = new SourceProvider
            {
                PrimaryIdScheme = new("stream", "audio-hash"), ManagesAccountAccess = true, DeniedSongId = "1"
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
            Assert.Null(result.AccessFailure);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class SourceProvider : IMusicProvider, IPlaybackProvider
    {
        public string? SignedOutAccountId { get; init; }
        public string Id { get; init; } = "stream";
        public bool ManagesAccountAccess { get; init; }
        public bool Denied { get; init; }
        public string? DeniedSongId { get; init; }
        public ProviderDescriptor Descriptor => new("Test", "Test playback source");
        public MusicIdScheme PrimaryIdScheme { get; init; } = new("stream", "track-id");
        public List<ExternalMusicIdentity> Attempts { get; } = [];
        public int Calls => Attempts.Count;

        public Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken = default)
        {
            Attempts.Add(identity);
            if (Denied || DeniedSongId is not null && identity.GetValue("song-id") == DeniedSongId)
                throw new PlaybackSourceUnavailableException("Membership required.") { Issue = PlaybackIssue.Membership };
            if (ManagesAccountAccess) quality = AudioQuality.Low;
            if (identity.GetValue("song-id") == "5") return Task.FromResult<PlaybackSource?>(null);
            return Task.FromResult<PlaybackSource?>(new HttpPlaybackSource
            {
                Uri = new Uri("https://example.invalid/song.flac"),
                Quality = quality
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
