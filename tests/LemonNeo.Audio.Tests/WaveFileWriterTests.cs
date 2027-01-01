using System.Buffers.Binary;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Audio.Tests;

[Collection("BASS")]
public sealed class WaveFileWriterTests
{
    [BassFact]
    public async Task Packed24BitMonoAcrossArbitraryBlocksExcludesRiffPadding()
    {
        await using var engine = new AudioEngine(NullLogger<AudioEngine>.Instance, new WebProxy());
        engine.Initialize(new());
        var path = Path.GetTempFileName();
        try
        {
            var wave = ExtensibleWave();
            using var writer = new WaveFileWriter(engine, path);
            foreach (var b in wave.AsSpan(0, 72).ToArray()) writer.Write([b]);
            for (var offset = 72; offset < wave.Length; offset += 4093)
                writer.Write(wave.AsSpan(offset, Math.Min(4093, wave.Length - offset)));
            writer.Finish();
            Assert.True(writer.Encoded);
            writer.Verify(CancellationToken.None);
            Assert.True(new FileInfo(path).Length > wave.Length); // Still FLAC for incompressible samples.
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(16, 1)] // Only 16 valid bits in a 24-bit container.
    [InlineData(24, 3)] // IEEE float subformat.
    public void UnsupportedExtensibleHeaderPreservesAllInputBytes(byte validBits, byte subtype)
    {
        var wave = ExtensibleWave();
        wave[38] = validBits;
        wave[44] = subtype;
        var header = WaveHeader.Probe(wave);
        Assert.Equal(0u, header!.Value.DataLength);
        var path = Path.GetTempFileName();
        try
        {
            using var writer = new WaveFileWriter(null, path);
            writer.Write(wave);
            writer.Finish();
            Assert.False(writer.EncoderUnavailable);
            Assert.Equal(wave, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    private static byte[] ExtensibleWave()
    {
        const int size = 3 * 96001;
        var bytes = new byte[68 + size + 1];
        new Random(733).NextBytes(bytes.AsSpan(68, size));
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        bytes[16] = 40;
        bytes[20] = 0xfe;
        bytes[21] = 0xff;
        bytes[22] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 96000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 288000);
        bytes[32] = 3;
        bytes[34] = 24;
        bytes[36] = 22;
        bytes[38] = 24;
        bytes[40] = 4;
        new Guid("00000001-0000-0010-8000-00aa00389b71").TryWriteBytes(bytes.AsSpan(44));
        "data"u8.CopyTo(bytes.AsSpan(60));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(64), size);
        return bytes;
    }
}
