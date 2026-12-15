using System.Net;
using System.Net.Sockets;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio.Tests;

internal sealed class BassFactAttribute : FactAttribute
{
    public BassFactAttribute()
    {
        if (!File.Exists(BassRuntime.LibraryPath("bassmix"))) Skip = "Requires native BASSmix binaries.";
    }
}

// BASS devices are process-wide. Serialize with the native PCM tests.
[Collection("BASS")]
public sealed class AudioEngineTests
{
    private static readonly Track Track = new() { Id = new("local", "test"), Title = "Silent test" };

    // One frame of 4096 silent stereo samples, 16-bit, 44.1 kHz.
    private static readonly byte[] Flac =
        Convert.FromBase64String("ZkxhQ4AAACIQABAAAAAOAAAOCsRC8AAAEADOM4/miZd4qs/ChBTy2UmL//jJGADCAAAAAAAAuO4=");

    [BassFact]
    public async Task PreparedStreamsHaveIndependentLifetimesAndDecodeWithoutAnOutputDevice()
    {
        await using var engine = new AudioEngine(NullLogger<AudioEngine>.Instance, new WebProxy());
        engine.Initialize(new());
        Assert.True(engine.IsAvailable, engine.InitializationError);
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.audio");
        try
        {
            await File.WriteAllBytesAsync(file, Flac);
            var source = new FilePlaybackSource(file);
            using var first = await engine.PrepareAsync(Track, source);
            using var second = await engine.PrepareAsync(Track, source);
            Assert.True(second.TrySetStartPosition(TimeSpan.FromMilliseconds(35)));
            // Timeline is published only after activation. Inspect the underlying decoder before handoff.
            Assert.InRange(BassApi.BASS_ChannelBytes2Seconds(second.Source,
                BassApi.BASS_ChannelGetPosition(second.Source)), 0.034, 0.036);
            Assert.Equal(0, BassApi.BASS_ChannelGetPosition(first.Source));
            first.Dispose();
            Assert.Null(first.AudioInfo);
            Assert.Throws<ObjectDisposedException>(() => first.ApplyProfile(new()));
            Assert.Equal(PlayerState.Stopped, second.State);
            Assert.Equal("FLAC", second.AudioInfo?.Codec);
            Assert.Equal(44100, second.AudioInfo?.SampleRateHz);
            second.ApplyProfile(new DecodeProfile { Speed = 1.25, PreampDb = -3 });
            Assert.False(second.TryGetFftData(new float[second.FftBinCount]));
        }
        finally { File.Delete(file); }
    }

    [BassFact]
    public async Task DirectHttpStreamForwardsTheSameEncodedBytesToTheCache()
    {
        await using var engine = new AudioEngine(NullLogger<AudioEngine>.Instance, new WebProxy());
        engine.Initialize(new());
        Assert.True(engine.IsAvailable, engine.InitializationError);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var source = new HttpPlaybackSource { Uri = new Uri($"http://{server.LocalEndpoint}/audio") };
        using var sink = new Download();
        var preparation = engine.PrepareAsync(Track, source, sink, token);
        using var client = await server.AcceptTcpClientAsync(token);
        using var connection = client.GetStream();
        using var reader = new StreamReader(connection);
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        await connection.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Length: {Flac.Length}\r\nContent-Type: audio/flac\r\nConnection: close\r\n\r\n"), token);
        await connection.WriteAsync(Flac, token);
        client.Client.Shutdown(SocketShutdown.Send);
        using var stream = await preparation.WaitAsync(token);
        Assert.Equal("FLAC", stream.AudioInfo?.Codec);
        await sink.Completed.Task.WaitAsync(token);
        Assert.Equal(Flac.Length, sink.Length);
        Assert.Equal(Flac, sink.Bytes.ToArray());
        Assert.False(server.Pending());
    }

    private sealed class Download : IPlaybackDownloadSink
    {
        public MemoryStream Bytes { get; } = new();
        public long? Length { get; private set; }
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void SetExpectedLength(long? length) => Length = length;
        public void Write(ReadOnlySpan<byte> chunk) => Bytes.Write(chunk);
        public void Complete() => Completed.TrySetResult();
        public void Abort() => Completed.TrySetCanceled();
        public void Dispose() => Bytes.Dispose();
    }
}
