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

    [BassFact]
    public async Task HiResWavStreamKeepsItsRateDepthAndCanSeek()
    {
        await using var engine = new AudioEngine(NullLogger<AudioEngine>.Instance, new WebProxy());
        engine.Initialize(new());
        Assert.True(engine.IsAvailable, engine.InitializationError);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var wav = BuildWav(sampleRate: 192_000, bits: 24, channels: 2, frames: 192_000 / 2);
        var serve = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await server.AcceptTcpClientAsync(token); }
                catch (Exception) when (token.IsCancellationRequested) { break; }
                using (client)
                {
                    try
                    {
                        using var connection = client.GetStream();
                        using var reader = new StreamReader(connection);
                        var request = await reader.ReadLineAsync(token);
                        if (request is null) continue;
                        string? range = null;
                        while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
                            if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                                range = line["Range:".Length..].Trim();
                        var (status, body) = Slice(wav, range);
                        var headers = $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n" +
                            $"Content-Type: audio/wav\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";
                        await connection.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headers), token);
                        await connection.WriteAsync(body, token);
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                    catch (Exception) when (token.IsCancellationRequested)
                    {
                    }
                }
            }
        });
        try
        {
            var source = new HttpPlaybackSource
            {
                Uri = new Uri($"http://{server.LocalEndpoint}/audio.wav"),
                Quality = AudioQuality.HiRes
            };
            using var stream = await engine.PrepareAsync(Track, source, null, token);
            Assert.Equal("PCM", stream.AudioInfo?.Codec);
            Assert.True(stream.AudioInfo?.IsLossless);
            Assert.Equal(192_000, stream.AudioInfo?.SampleRateHz);
            Assert.Equal(24, stream.AudioInfo?.BitsPerSample);
            Assert.Equal(2, stream.AudioInfo?.Channels);
            Assert.True(stream.TrySetStartPosition(TimeSpan.FromMilliseconds(50)));
            Assert.InRange(BassApi.BASS_ChannelBytes2Seconds(stream.Source,
                BassApi.BASS_ChannelGetPosition(stream.Source)), 0.045, 0.055);
        }
        finally
        {
            timeout.Cancel();
            server.Stop();
            try { await serve.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { }
        }
    }

    private static byte[] BuildWav(int sampleRate, int bits, int channels, int frames)
    {
        var bytesPerSample = bits / 8;
        var blockAlign = channels * bytesPerSample;
        var dataLength = frames * blockAlign;
        using var stream = new MemoryStream(44 + dataLength);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write((short)bits);
        writer.Write("data"u8);
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
        writer.Flush();
        return stream.ToArray();
    }

    private static (string Status, byte[] Body) Slice(byte[] wav, string? range)
    {
        if (range is null || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return ("200 OK", wav);
        var parts = range["bytes=".Length..].Split('-', 2);
        if (!int.TryParse(parts[0], out var start) || start < 0 || start >= wav.Length) return ("200 OK", wav);
        var end = parts.Length == 2 && int.TryParse(parts[1], out var parsed)
            ? Math.Min(parsed, wav.Length - 1) : wav.Length - 1;
        if (end < start) return ("200 OK", wav);
        return ($"206 Partial Content\r\nContent-Range: bytes {start}-{end}/{wav.Length}",
            wav.AsSpan(start, end - start + 1).ToArray());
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
