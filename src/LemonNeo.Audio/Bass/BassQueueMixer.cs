using Un4seen.Bass;
using Un4seen.Bass.AddOn.Mix;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

internal static class BassQueueMixer
{
    // BASSmix 2.4.13 bassmix.h. The bundled Bass.Net predates these two constants.
    private const BASSFlag Queue = (BASSFlag)0x8000;
    private const BASSActive Queued = (BASSActive)6;
    internal const BASSFlag Flags = BASSFlag.BASS_SAMPLE_FLOAT | BASSFlag.BASS_MIXER_END | Queue;

    // LIMIT would return a short block at EOF instead of filling it from the next source.
    internal static bool Add(int mixer, int input) =>
        BassMix.BASS_Mixer_StreamAddChannel(mixer, input,
            BASSFlag.BASS_MIXER_BUFFER | BASSFlag.BASS_MIXER_DOWNMIX | BASSFlag.BASS_MIXER_NORAMPIN);

    // With the output paused, flushing the mixer preserves a waiting successor.
    // A finished input may be detached when the playback buffer is flushed.
    internal static bool Seek(int mixer, int input, long position)
    {
        var attached = BassMix.BASS_Mixer_ChannelGetMixer(input) == mixer;
        var positioned = attached
            ? BassMix.BASS_Mixer_ChannelSetPosition(input, position, BASSMode.BASS_POS_BYTE)
            : BassApi.BASS_ChannelSetPosition(input, position, BASSMode.BASS_POS_BYTE);
        if (!positioned) return false;
        if (!BassApi.BASS_ChannelSetPosition(mixer, 0L, BASSMode.BASS_POS_BYTE))
            throw AudioEngine.BassFailure("flush queued audio after seeking");
        if (BassMix.BASS_Mixer_ChannelGetMixer(input) != mixer && !Add(mixer, input))
            throw AudioEngine.BassFailure("restore the mixer input after seeking");
        return true;
    }

    internal static bool HasReachedOutput(int input) => BassMix.BASS_Mixer_ChannelGetPosition(input) > 0;

    // Bass.Net emulates this query, returning PLAYING for inputs that are still queued.
    [System.Runtime.InteropServices.DllImport("bassmix", ExactSpelling = true)]
    private static extern BASSActive BASS_Mixer_ChannelIsActive(int input);

    internal static bool IsWaiting(int input) => BASS_Mixer_ChannelIsActive(input) == Queued;

    internal static bool TryRemove(int mixer, int input)
    {
        if (!BassApi.BASS_ChannelLock(mixer, true)) return false;
        try
        {
            return IsWaiting(input) && BassMix.BASS_Mixer_ChannelRemove(input);
        }
        finally { BassApi.BASS_ChannelLock(mixer, false); }
    }
}
