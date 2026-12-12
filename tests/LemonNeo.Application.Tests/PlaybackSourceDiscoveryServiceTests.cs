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

            var result = await discovery.FindAsync(track, request);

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
