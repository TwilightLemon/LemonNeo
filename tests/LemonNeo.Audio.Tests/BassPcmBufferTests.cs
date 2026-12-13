using Un4seen.Bass;
using Un4seen.Bass.AddOn.Fx;
using Un4seen.Bass.AddOn.Mix;
using Xunit;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio.Tests;

// Exercise the native decoder and BASSmix without opening an audio device.
[Collection("BASS")]
public sealed class BassPcmBufferTests : IDisposable
{
    private const BASSFlag Decode = BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_SAMPLE_FLOAT;
    private const int Rate = 48000;
    private const int Block = Rate / 100 * 2 * sizeof(float);

    public BassPcmBufferTests()
    {
        BassRuntime.EnsureLoaded();
        Assert.True(BassApi.BASS_Init(0, Rate, BASSInit.BASS_DEVICE_DEFAULT, IntPtr.Zero));
    }

    public void Dispose() => BassApi.BASS_Free();

    private static int Mixer(BassPcmBuffer buffer)
    {
        var mixer = BassMix.BASS_Mixer_StreamCreate(Rate, 2, Decode | BASSFlag.BASS_MIXER_POSEX | BassQueueMixer.Flags);
        Assert.True(BassQueueMixer.Add(mixer, buffer.Channel));
        return mixer;
    }

    [BassFact]
    public void NativeQueueFillsAcrossBoundaryWithoutRampsAndTracksAudiblePosition()
    {
        var mixer = BassMix.BASS_Mixer_StreamCreate(Rate, 2,
            BassQueueMixer.Flags | BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_MIXER_POSEX);
        Assert.NotEqual(0, mixer);
        Assert.True(BassApi.BASS_ChannelSetAttribute(mixer, BASSAttribute.BASS_ATTRIB_MIXER_LATENCY, .01f));
        var random = new Random(242);
        var expected = Enumerable.Range(0, 3400).Select(_ => random.NextSingle() - .5f).ToArray();
        int Add(float[] samples)
        {
            var input = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
            Assert.True(BassApi.BASS_StreamPutData(input, samples,
                samples.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
            Assert.True(BassQueueMixer.Add(mixer, input));
            return input;
        }

        var first = Add(expected[..1400]);
        var removed = Add(expected);
        Assert.True(BassQueueMixer.TryRemove(mixer, removed));
        var next = Add(expected[1400..]);
        var result = new List<float>();
        var block = new float[1024];
        for (var i = 0; i < 4; i++)
        {
            var bytes = BassApi.BASS_ChannelGetData(mixer, block, block.Length * sizeof(float));
            Assert.Equal(i == 3 ? 328 * sizeof(float) : 4096, bytes);
            result.AddRange(block[..(bytes / sizeof(float))]);
            Assert.Equal(i >= 2, BassQueueMixer.HasReachedOutput(next));
            // Already mixed but not yet audible. A queue edit now requires a flush.
            if (i == 1) Assert.False(BassQueueMixer.TryRemove(mixer, next));
        }
        Assert.Equal(expected, result.ToArray());
        Assert.Equal(-1, BassApi.BASS_ChannelGetData(mixer, block, 4096));
        foreach (var handle in new[] { mixer, first, removed, next }) BassApi.BASS_StreamFree(handle);
    }

    [BassFact]
    public void SeekingCurrentInputPreservesTheEntirePrefetchedSuccessor()
    {
        var mixer = BassMix.BASS_Mixer_StreamCreate(Rate, 2, Decode | BASSFlag.BASS_MIXER_POSEX | BassQueueMixer.Flags);
        var current = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var next = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var block = new float[Block / sizeof(float)];
        var random = new Random(57);
        var head = Enumerable.Range(0, block.Length * 2).Select(_ => random.NextSingle() - .5f).ToArray();
        Assert.True(BassApi.BASS_StreamPutData(next, head,
            head.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
        using var prefetched = new BassPcmBuffer(next, Rate, 2);
        prefetched.Start();
        prefetched.Pause();
        Assert.True(BassQueueMixer.Add(mixer, current));
        Assert.True(BassQueueMixer.Add(mixer, prefetched.Channel));
        for (var i = 0; i < 3; i++)
        {
            Assert.True(BassApi.BASS_StreamPutData(current, block, Block) >= Block);
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.True(BassQueueMixer.IsWaiting(prefetched.Channel));
            Assert.True(BassQueueMixer.Seek(mixer, current, 0));
            Assert.True(BassQueueMixer.IsWaiting(prefetched.Channel));
        }

        // A very short tail and the next track's first samples belong to the same read.
        float[] tail = [.25f, .25f];
        Assert.True(BassApi.BASS_StreamPutData(current, tail,
            tail.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
        var output = new float[tail.Length + head.Length];
        Assert.Equal(output.Length * sizeof(float), BassApi.BASS_ChannelGetData(mixer, output, output.Length * sizeof(float)));
        Assert.Equal(tail, output[..tail.Length]);
        Assert.Equal(head, output[tail.Length..]);
        Assert.False(BassQueueMixer.IsWaiting(prefetched.Channel));
        BassApi.BASS_StreamFree(mixer);
        BassApi.BASS_StreamFree(current);
        BassApi.BASS_StreamFree(next);
    }

    [BassFact]
    public void NativeQueueNeverSkipsStarvedPcmAndConvertsNextRate()
    {
        var mixer = BassMix.BASS_Mixer_StreamCreate(Rate, 2,
            BassQueueMixer.Flags | BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_MIXER_POSEX);
        var first = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var second = BassApi.BASS_StreamCreate(44100, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var head = new float[2 * 4410];
        Array.Fill(head, -.5f);
        Assert.True(BassApi.BASS_StreamPutData(second, head,
            head.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
        using var a = new BassPcmBuffer(first, Rate, 2);
        using var b = new BassPcmBuffer(second, 44100, 2);
        b.Start();
        Assert.True(BassQueueMixer.Add(mixer, a.Channel));
        Assert.True(BassQueueMixer.Add(mixer, b.Channel));
        var block = new float[Block / sizeof(float)];
        Assert.Equal(0, BassApi.BASS_ChannelGetData(mixer, block, Block));
        Assert.False(BassQueueMixer.HasReachedOutput(b.Channel));
        var tail = new float[block.Length / 2];
        Array.Fill(tail, .25f);
        Assert.True(BassApi.BASS_StreamPutData(first, tail,
            tail.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
        a.Start();
        a.Pause();
        Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
        Assert.Equal(tail, block[..tail.Length]);
        Assert.Equal(-.5f, block[^1], 3);
        Assert.True(BassQueueMixer.HasReachedOutput(b.Channel));
        BassApi.BASS_StreamFree(mixer);
        BassApi.BASS_StreamFree(first);
        BassApi.BASS_StreamFree(second);
    }

    [BassFact]
    public void OutputFadesAreContinuousAndDoNotOverwriteSourceVolume()
    {
        var input = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var pcm = new float[Rate * 2];
        Array.Fill(pcm, .8f);
        Assert.True(BassApi.BASS_StreamPutData(input, pcm, pcm.Length * sizeof(float)) > 0);
        Assert.True(BassApi.BASS_ChannelSetAttribute(input, BASSAttribute.BASS_ATTRIB_VOL, .5f));
        var mixer = BassMix.BASS_Mixer_StreamCreate(Rate, 2, Decode);
        Assert.True(BassMix.BASS_Mixer_StreamAddChannel(mixer, input, BASSFlag.BASS_MIXER_NORAMPIN));
        float Read(int milliseconds)
        {
            var bytes = milliseconds * Block / 10;
            Assert.Equal(bytes, BassApi.BASS_ChannelGetData(mixer, pcm, bytes));
            return pcm[bytes / sizeof(float) - 1];
        }

        Assert.True(BassPlaybackFade.EnvelopeFade(mixer, input, true));
        Assert.InRange(Read(60), .19f, .21f);
        Assert.InRange(pcm[0], 0, .001f);
        Assert.InRange(Read(60), .399f, .401f);
        Assert.True(BassPlaybackFade.EnvelopeFade(mixer, input, false));
        var halfway = Read(45);
        Assert.InRange(halfway, .19f, .21f);
        Assert.True(BassPlaybackFade.EnvelopeFade(mixer, input, true, reverse: true));
        Assert.InRange(Read(120), .399f, .401f);
        Assert.InRange(Math.Abs(pcm[0] - halfway), 0, .001f);
        Assert.True(BassPlaybackFade.EnvelopeFade(mixer, input, false));
        Assert.InRange(Math.Abs(Read(90)), 0, .001f);
        Assert.Equal(0, Read(10));
        float volume = 0;
        Assert.True(BassApi.BASS_ChannelGetAttribute(input, BASSAttribute.BASS_ATTRIB_VOL, ref volume));
        Assert.Equal(.5f, volume);
        BassPlaybackFade.ClearEnvelope(input);
        Assert.InRange(Read(30), .399f, .401f);
        BassApi.BASS_StreamFree(mixer);
        BassApi.BASS_StreamFree(input);
    }

    [BassFact]
    public void PauseRetainsTheQueueAndShortFinalBlockDrainsExactlyOnce()
    {
        var source = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var samples = new float[Block * 19 / sizeof(float) + 26];
        var random = new Random(21);
        for (var i = 0; i < samples.Length; i++) samples[i] = random.NextSingle() - .5f;
        Assert.True(BassApi.BASS_StreamPutData(source, samples,
            samples.Length * sizeof(float) | (int)BASSStreamProc.BASS_STREAMPROC_END) > 0);
        using var buffer = new BassPcmBuffer(source, Rate, 2);
        var mixer = Mixer(buffer);
        buffer.Start();
        buffer.Pause();
        var block = new float[Block / sizeof(float)];
        Assert.Equal(15 * Block, BassApi.BASS_StreamPutData(buffer.Channel, IntPtr.Zero, 0));
        var output = new List<float>();
        for (var i = 0; i < 20; i++)
        {
            if (i == 10) buffer.Start();
            var read = BassApi.BASS_ChannelGetData(mixer, block, Block);
            Assert.True(read > 0);
            output.AddRange(block.AsSpan(0, read / sizeof(float)).ToArray());
        }
        Assert.Equal(samples, output.ToArray());
        Assert.Equal(-1, BassApi.BASS_ChannelGetData(mixer, block, Block));
        Assert.Equal(BASSActive.BASS_ACTIVE_STOPPED, BassApi.BASS_ChannelIsActive(mixer));
        BassApi.BASS_StreamFree(mixer);
    }

    [BassFact]
    public void TemporaryStarvationDoesNotEndTheStream()
    {
        var source = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        using var buffer = new BassPcmBuffer(source, Rate, 2);
        var mixer = Mixer(buffer);
        buffer.Start();
        var block = new float[Block / sizeof(float)];
        Assert.Equal(0, BassApi.BASS_ChannelGetData(mixer, block, Block));
        Assert.NotEqual(BASSActive.BASS_ACTIVE_STOPPED, BassApi.BASS_ChannelIsActive(mixer));
        Array.Fill(block, .5f);
        Assert.Equal(Block, BassApi.BASS_StreamPutData(source, block, Block));
        Assert.True(SpinWait.SpinUntil(() => BassApi.BASS_StreamPutData(buffer.Channel, IntPtr.Zero, 0) >= Block, 2000));
        Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
        Assert.Equal(.5f, block[^1]);
        BassApi.BASS_StreamFree(mixer);
    }

    [BassFact]
    public void VolumeAppliesOnceAtConsumptionEvenToAlreadyQueuedAudio()
    {
        var source = BassApi.BASS_StreamCreate(Rate, 2, Decode, BASSStreamProc.STREAMPROC_PUSH);
        var samples = new float[Block * 16 / sizeof(float)];
        Array.Fill(samples, .5f);
        Assert.True(BassApi.BASS_StreamPutData(source, samples, samples.Length * sizeof(float)) > 0);
        Assert.True(BassApi.BASS_ChannelSetAttribute(source, BASSAttribute.BASS_ATTRIB_VOL, .5f));
        using var buffer = new BassPcmBuffer(source, Rate, 2);
        Assert.True(BassApi.BASS_ChannelSetAttribute(buffer.Channel, BASSAttribute.BASS_ATTRIB_VOL, .5f));
        var mixer = Mixer(buffer);
        buffer.Start();
        buffer.Pause();
        Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, samples, Block));
        Assert.Equal(.25f, samples[Block / sizeof(float) - 1]);
        Assert.True(BassApi.BASS_ChannelSetAttribute(buffer.Channel, BASSAttribute.BASS_ATTRIB_VOL, 0));
        Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, samples, Block));
        Assert.Equal(0, samples[Block / sizeof(float) - 1]);
        BassApi.BASS_StreamFree(mixer);
    }

    [BassFact]
    public void AudiblePositionTracksTempoAndSeekingFlushesEvenAfterEnd()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("RIFF"u8);
                writer.Write(Rate * 4 + 36);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(Rate);
                writer.Write(Rate * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(Rate * 4);
                for (var i = 0; i < Rate * 2; i++) writer.Write((short)(i < Rate ? 8192 : -8192));
            }
            var file = BassApi.BASS_StreamCreateFile(path, 0, 0, Decode);
            var source = BassFx.BASS_FX_TempoCreate(file, Decode | BASSFlag.BASS_FX_FREESOURCE);
            Assert.True(BassApi.BASS_ChannelSetAttribute(source, BASSAttribute.BASS_ATTRIB_TEMPO, 50));
            using var buffer = new BassPcmBuffer(source, Rate, 2);
            var mixer = Mixer(buffer);
            var block = new float[Block / sizeof(float)];
            long Position() => buffer.MediaPosition(BassMix.BASS_Mixer_ChannelGetPosition(buffer.Channel));
            buffer.Start();
            buffer.Pause();
            Assert.Equal(0, Position());
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(Block * 3 / 2, Position());
            Assert.True(BassApi.BASS_ChannelSetAttribute(source, BASSAttribute.BASS_ATTRIB_TEMPO, 0));
            buffer.Start();
            buffer.Pause();
            // The first 15 blocks still play at 1.5x. BASS FX can also have
            // some old-tempo samples internally before switching to 1x.
            for (var i = 1; i < 15; i++) Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(15 * Block * 3 / 2, Position());
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(BassApi.BASS_ChannelGetPosition(source), Position());
            buffer.Start();
            buffer.Pause();
            for (var i = 0; i < 14; i++) Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            var before = Position();
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(before + Block, Position());
            Assert.Equal(BassApi.BASS_ChannelGetPosition(source), Position());
            Assert.True(buffer.Seek(95 * Block, mixer));
            buffer.Start();
            buffer.Pause();
            Assert.Equal(95 * Block, Position());
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(-.25f, block[^1], 3);
            for (var i = 0; i < 5; i++) BassApi.BASS_ChannelGetData(mixer, block, Block);
            Assert.Equal(BASSActive.BASS_ACTIVE_STOPPED, BassApi.BASS_ChannelIsActive(mixer));
            Assert.True(buffer.Seek(0, mixer));
            buffer.Start();
            Assert.Equal(Block, BassApi.BASS_ChannelGetData(mixer, block, Block));
            Assert.Equal(.25f, block[^1], 3);
            Assert.Equal(Block, Position());
            buffer.Pause();
            BassApi.BASS_StreamFree(mixer);
            BassApi.BASS_StreamFree(source);
        }
        finally { File.Delete(path); }
    }
}

