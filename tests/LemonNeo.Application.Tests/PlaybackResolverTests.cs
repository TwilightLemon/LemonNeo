using System.Net;
using System.Net.Sockets;
using System.Text;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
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

    private async Task<string> RespondAsync(string failureStatus = "200 OK")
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
        await connection.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nContent-Type: {(wave ? "audio/wav" : "audio/flac")}\r\nConnection: close\r\n\r\n"), token);
        await connection.WriteAsync(body, token);
        client.Client.Shutdown(SocketShutdown.Send);
        return path;
    }

    private static byte[] CreateWave()
    {
        const int sampleRate = 8000;
        const short channels = 1;
        const short bitsPerSample = 16;
        const int sampleCount = 8000;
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
        Assert.Equal(".wav", Path.GetExtension(cached.Path));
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
