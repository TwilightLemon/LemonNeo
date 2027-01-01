using System.Net;
using System.Net.Sockets;
using System.Text;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Library;
using LemonNeo.Application.Providers;
using LemonNeo.Audio;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackResolverTests : IAsyncLifetime
{
    // The same silent 16-bit FLAC frame used in AudioEngineTests.
    private static readonly byte[] Flac = Convert.FromBase64String(
        "ZkxhQ4AAACIQABAAAAAOAAAOCsRC8AAAEADOM4/miZd4qs/ChBTy2UmL//jJGADCAAAAAAAAuO4=");
    private static readonly byte[] Wave = CreateWave();
    private static readonly Track Song = new() { Id = new("test", "42"), Title = "Song" };
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("LemonNeo-resolve-");
    private readonly AudioEngine _engine = new(NullLogger<AudioEngine>.Instance, new WebProxy());
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(15));
    private readonly TcpListener _server = new(IPAddress.Loopback, 0);
    private readonly PlaybackAudioCache _cache;

    public PlaybackResolverTests()
    {
        _engine.Initialize(new());
        _cache = new(() => _directory.FullName, NullLogger<PlaybackAudioCache>.Instance);
        _server.Start();
    }

    private PlaybackResolver Resolver(params Provider[] sources)
    {
        Assert.True(_engine.IsAvailable, _engine.InitializationError);
        var registry = new ProviderRegistry(sources);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        return new(registry, registry, _engine, new(registry, metadata, _cache), _cache);
    }

    private HttpPlaybackSource Source(string name, AudioQuality quality = AudioQuality.Lossless) =>
        new() { Uri = new($"http://{_server.LocalEndpoint}/{name}"), Quality = quality,
            Headers = new Dictionary<string, string> { ["X-Source"] = name } };

    private async Task<string> RespondAsync(string failureStatus = "200 OK", bool omitLength = false, bool truncate = false)
    {
        var token = _timeout.Token;
        using var client = await _server.AcceptTcpClientAsync(token);
        using var connection = client.GetStream();
        using var reader = new StreamReader(connection);
        var request = await reader.ReadLineAsync(token);
        var path = request!.Split(' ')[1].TrimStart('/');
        var status = path == "broken" ? failureStatus : "200 OK";
        var wave = path.EndsWith(".wav", StringComparison.Ordinal);
        var body = path == "broken" ? "<html>Unavailable</html>"u8.ToArray() : wave ? Wave : Flac;
        var headers = new List<string>();
        while (await reader.ReadLineAsync(token) is { Length: > 0 } header) headers.Add(header);
        Assert.Contains("X-Source: " + path, headers);
        var length = omitLength ? "" : $"Content-Length: {body.Length}\r\n";
        await connection.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\n{length}Content-Type: {(wave ? "audio/wav" : "audio/flac")}\r\nConnection: close\r\n\r\n"), token);
        await connection.WriteAsync(truncate ? body.AsMemory(0, body.Length - 1) : body, token);
        client.Client.Shutdown(SocketShutdown.Send);
        return path;
    }

    internal static byte[] CreateWave(short bitsPerSample = 16, short channels = 1, int sampleRate = 8000,
        int sampleCount = 8000)
    {
        var dataLength = sampleCount * channels * bitsPerSample / 8;
        var wave = new byte[44 + dataLength];
        using var writer = new BinaryWriter(new MemoryStream(wave));
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bitsPerSample / 8);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        return wave;
    }

    private TrackExportService Exporter(HttpClient client, ImageCache images, params Provider[] sources)
    {
        var registry = new ProviderRegistry(sources);
        var metadata = new MetadataService(registry, new TrackLookupService(registry));
        return new(new(registry, metadata, _cache), new(registry, metadata), images, client, _engine);
    }

    private sealed class Reports(Action<TrackExportProgress> report) : IProgress<TrackExportProgress>
    {
        public void Report(TrackExportProgress value) => report(value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpExportReadsOnceAndVerifiesTaggedFlac(bool omitLength)
    {
        using var client = new HttpClient();
        await using var images = new ImageCache(() => _directory.FullName, client, NullLogger<ImageCache>.Instance);
        var provider = new Provider("a", _ => Source("song.wav"));
        var stages = new List<TrackExportStage>();
        var export = Exporter(client, images, provider).ExportAsync(Song, _directory.FullName,
            AudioQuality.Lossless, false, true, _timeout.Token, progress: new Reports(p => stages.Add(p.Stage)));
        Assert.Equal("song.wav", await RespondAsync(omitLength: omitLength));
        var result = await export;
        Assert.Equal(".flac", Path.GetExtension(result.OutputPath));
        Assert.False(result.WaveFallback);
        Assert.False(result.TagsUnsupported);
        Assert.Contains(TrackExportStage.Encoding, stages);
        Assert.Contains(TrackExportStage.Verifying, stages);
        Assert.Equal(TrackExportStage.Publishing, stages.Last());
        using var tagged = TagLib.File.Create(result.OutputPath);
        Assert.Equal(Song.Title, tagged.Tag.Title);
        Assert.Single(provider.Calls);
        Assert.False(_server.Pending());
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public async Task TruncatedWavDoesNotPublishEvenWithoutHttpLength()
    {
        using var client = new HttpClient();
        await using var images = new ImageCache(() => _directory.FullName, client, NullLogger<ImageCache>.Instance);
        var export = Exporter(client, images, new Provider("a", _ => Source("song.wav")))
            .ExportAsync(Song, _directory.FullName, AudioQuality.Lossless, false, false, _timeout.Token);
        await RespondAsync(omitLength: true, truncate: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => export);
        Assert.Empty(_directory.GetFiles());
    }

    [Fact]
    public async Task AbortedCacheDownloadDoesNotPublishOrLeaveTemporaryFiles()
    {
        var id = MusicCacheIdentity.FromTrackId(Song.Id);
        using var writer = _cache.Start(id, Source("partial.wav"), _engine)!;
        writer.SetAudioInfo(null);
        writer.SetExpectedLength(Wave.Length);
        writer.Write(Wave.AsSpan(0, Wave.Length / 2));
        writer.Abort();
        while (Directory.EnumerateFiles(_cache.DirectoryPath, "*.part").Any())
            await Task.Delay(10, _timeout.Token);
        Assert.Empty(Directory.EnumerateFiles(_cache.DirectoryPath));
    }

    [Fact]
    public async Task CachedFlacWinsOverOnlineSourceAndRemainsUnchanged()
    {
        var id = MusicCacheIdentity.FromTrackId(Song.Id);
        using var writer = _cache.Start(id, Source("cached.flac"), _engine)!;
        writer.SetExpectedLength(Flac.Length);
        writer.SetAudioInfo(null);
        writer.Write(Flac);
        writer.Complete();
        using var client = new HttpClient();
        await using var images = new ImageCache(() => _directory.FullName, client, NullLogger<ImageCache>.Instance);
        var provider = new Provider("a", _ => Source("online.wav", AudioQuality.HiRes));
        var stages = new List<TrackExportStage>();
        var export = await Exporter(client, images, provider).ExportAsync(Song, _directory.FullName,
            AudioQuality.HiRes, false, false, _timeout.Token, progress: new Reports(p => stages.Add(p.Stage)));
        Assert.Empty(provider.Calls);
        Assert.DoesNotContain(TrackExportStage.Encoding, stages);
        Assert.Equal(Flac, await File.ReadAllBytesAsync(export.OutputPath));
        Assert.NotNull(await _cache.TryGetAsync(id, AudioQuality.Lossless));
    }

    [Fact]
    public async Task Local24BitWavEncodesWithoutChangingTheSourceAndCancellationRemovesPartialOutput()
    {
        var source = Path.Combine(_directory.FullName, "测试.audio");
        var wave = CreateWave(24, 2, 96000, 120001);
        new Random(123).NextBytes(wave.AsSpan(44));
        await File.WriteAllBytesAsync(source, wave);
        var track = Song with { ExternalIds = [new("file", source, "path")] };
        using var client = new HttpClient();
        await using var images = new ImageCache(() => _directory.FullName, client, NullLogger<ImageCache>.Instance);
        var exporter = Exporter(client, images);
        var result = await exporter.ExportAsync(track, _directory.FullName, AudioQuality.High, false, false);
        Assert.EndsWith(".flac", result.OutputPath);
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(track,
            _directory.FullName, AudioQuality.High, false, false, cts.Token,
            progress: new Reports(p => { if (p.Stage == TrackExportStage.Encoding) cts.Cancel(); })));
        Assert.Equal(wave, await File.ReadAllBytesAsync(source));
        Assert.Equal(2, _directory.GetFiles().Length);
        Assert.Empty(_directory.GetFiles("*.part"));
    }

    [Fact]
    public async Task SplitWavHeaderAndLateLengthCanPublishAfterDisposal()
    {
        var id = MusicCacheIdentity.FromTrackId(Song.Id);
        using (var writer = _cache.Start(id, Source("no-extension"), _engine)!)
        {
            writer.Write(Wave.AsSpan(0, 3));
            for (var i = 3; i < Wave.Length; i += 37)
                writer.Write(Wave.AsSpan(i, Math.Min(37, Wave.Length - i)));
            writer.Complete();
            Assert.Null(await _cache.TryGetAsync(id, AudioQuality.Lossless));
            writer.SetAudioInfo(null);
            writer.SetExpectedLength(Wave.Length);
        }
        FilePlaybackSource? cached;
        while ((cached = await _cache.TryGetAsync(id, AudioQuality.Lossless)) == null)
            await Task.Delay(10, _timeout.Token);
        Assert.EndsWith(".flac", cached.Path);
    }

    [Theory]
    [InlineData("403 Forbidden")]
    [InlineData("200 OK")]
    public async Task BrokenUrlFallsThroughToAnotherProviderAndReusesItsStream(string status)
    {
        var first = new Provider("a", _ => Source("broken"));
        var second = new Provider("b", _ => Source("valid"));
        var open = Resolver(first, second).PrepareAsync(Song, new(AudioQuality.Lossless), _timeout.Token);
        Assert.Equal("broken", await RespondAsync(status));
        // Native decoders may retry a URL while probing the format.
        while (await RespondAsync(status) != "valid") { }
        using var prepared = await open.WaitAsync(_timeout.Token);
        Assert.Equal("b", prepared.SourceDetails.ProviderId);
        Assert.Equal("FLAC", prepared.Stream.AudioInfo?.Codec);
        Assert.Single(first.Calls);
        Assert.Single(second.Calls);
        Assert.False(_server.Pending());
    }

    [Fact]
    public async Task DecoderDowngradeContinuesAtTheSameTierBeforeReusingMeasuredAudio()
    {
        var first = new Provider("a", _ => Source("overstated", AudioQuality.HiRes));
        var second = new Provider("b", _ => null);
        var open = Resolver(first, second).PrepareAsync(Song, new(AudioQuality.HiRes), _timeout.Token);
        Assert.Equal("overstated", await RespondAsync());
        // The completed download may already be cached. Otherwise the deferred URL is reopened.
        while (!open.IsCompleted && !_server.Pending()) await Task.Delay(5, _timeout.Token);
        if (_server.Pending()) Assert.Equal("overstated", await RespondAsync());
        using var prepared = await open.WaitAsync(_timeout.Token);
        Assert.Equal(AudioQuality.Lossless, prepared.SourceDetails.Source.Quality);
        Assert.Equal([AudioQuality.HiRes], first.Calls);
        Assert.Equal([AudioQuality.HiRes], second.Calls);
        Assert.Null(await _cache.TryGetAsync(prepared.SourceDetails.SourceId, AudioQuality.HiRes));
    }

    [Fact]
    public async Task UnknownQualityIsMeasuredBeforeMovingToAnotherProvider()
    {
        var first = new Provider("a", _ => Source("unknown") with { Quality = null });
        var second = new Provider("b", _ => null);
        var open = Resolver(first, second).PrepareAsync(Song, new(AudioQuality.Lossless), _timeout.Token);
        Assert.Equal("unknown", await RespondAsync());
        using var prepared = await open.WaitAsync(_timeout.Token);
        Assert.Equal(AudioQuality.Lossless, prepared.SourceDetails.Source.Quality);
        Assert.Single(first.Calls);
        Assert.Empty(second.Calls);
    }

    [Fact]
    public async Task TransientLoopbackStreamIsNotWrittenToTheAudioCache()
    {
        var first = new Provider("a", _ => Source("transient") with { AllowCaching = false });
        var open = Resolver(first).PrepareAsync(Song, new(AudioQuality.Lossless), _timeout.Token);
        Assert.Equal("transient", await RespondAsync());
        using var prepared = await open.WaitAsync(_timeout.Token);
        Assert.Equal(AudioQuality.Lossless, prepared.SourceDetails.Source.Quality);
        Assert.NotNull(prepared.Stream.AudioInfo);
        Assert.Null(await _cache.TryGetAsync(prepared.SourceDetails.SourceId, AudioQuality.Lossless));
    }

    [Fact]
    public async Task LoopbackWavIsWrittenToTheAudioCache()
    {
        var first = new Provider("a", _ => Source("cached.wav"));
        var open = Resolver(first).PrepareAsync(Song, new(AudioQuality.Lossless), _timeout.Token);
        Assert.Equal("cached.wav", await RespondAsync());
        using var prepared = await open.WaitAsync(_timeout.Token);

        FilePlaybackSource? cached = null;
        while ((cached = await _cache.TryGetAsync(prepared.SourceDetails.SourceId, AudioQuality.Lossless)) is null)
        {
            if (_server.Pending()) await RespondAsync();
            else await Task.Delay(10, _timeout.Token);
        }

        Assert.True(prepared.SourceDetails.Source is HttpPlaybackSource { AllowCaching: true });
        Assert.Equal(".flac", Path.GetExtension(cached.Path));
        Assert.True(File.ReadAllBytes(cached.Path).AsSpan().StartsWith("fLaC"u8));
        using var replay = await Resolver(first).PrepareAsync(Song,
            new(AudioQuality.Lossless) { PreferCachedResources = true }, _timeout.Token);
        Assert.IsType<FilePlaybackSource>(replay.SourceDetails.Source);
        Assert.Equal("FLAC", replay.Stream.AudioInfo?.Codec);
        Assert.Equal(AudioQuality.Lossless, cached.Quality);
    }

    [Fact]
    public async Task InvalidCachedAudioIsEvictedBeforeTryingOnlineSources()
    {
        var id = MusicCacheIdentity.FromTrackId(Song.Id);
        using var writer = _cache.Start(id, Source("cached"));
        Assert.NotNull(writer);
        writer.SetExpectedLength(3);
        writer.Write("bad"u8);
        writer.Complete();
        writer.SetAudioInfo(null);
        Assert.NotNull(await _cache.TryGetAsync(id, AudioQuality.Lossless));
        var source = new Provider("a", _ => null);
        var error = await Assert.ThrowsAsync<PlaybackSourceUnavailableException>(() =>
            Resolver(source).PrepareAsync(Song, new() { PreferCachedResources = true }, _timeout.Token));
        Assert.Equal(PlaybackResolver.NoPlayableSource, error.Message);
        Assert.Null(await _cache.TryGetAsync(id, AudioQuality.Lossless));
        Assert.Equal(AudioQualities.Descending, source.Calls);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _server.Dispose();
        await _engine.DisposeAsync();
        _timeout.Dispose();
        _directory.Delete(recursive: true);
    }

    private sealed class Provider(string id, Func<AudioQuality, PlaybackSource?> resolve) : IMusicProvider, IPlaybackProvider
    {
        public string Id => id;
        public ProviderDescriptor Descriptor => new(id, "");
        public MusicIdScheme PrimaryIdScheme => new("test", "track-id");
        public List<AudioQuality> Calls { get; } = [];
        public Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken)
        {
            Calls.Add(quality);
            return Task.FromResult(resolve(quality));
        }
    }
}
