using Un4seen.Bass;
using Un4seen.Bass.AddOn.Mix;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Plugin.Bass;

internal static class BassPlaybackFade
{
    public const int InMs = 120;
    public const int OutMs = 90;
    private const BASSAttribute Volume = BASSAttribute.BASS_ATTRIB_VOL;
    private const BASSMIXEnvelope Envelope = BASSMIXEnvelope.BASS_MIXER_ENV_VOL;

    // BASS applies this gain after its playback buffer. The Windows default
    // output uses the mixer for this, leaving the user's source volume intact.
    public static void In(int channel, float target, bool reverse = false)
    {
        if (!reverse) BassApi.BASS_ChannelSetAttribute(channel, Volume, 0);
        if (!BassApi.BASS_ChannelSlideAttribute(channel, Volume, target, InMs))
            Reset(channel, target);
    }

    public static int Out(int channel) =>
        BassApi.BASS_ChannelSlideAttribute(channel, Volume, 0, OutMs) ? OutMs : 0;

    public static void Reset(int channel, float target) =>
        BassApi.BASS_ChannelSetAttribute(channel, Volume, target);

    // WASAPI/ASIO consume a decode-only mixer. Envelopes run in output frames
    // and multiply the input volume *after* prefetch, without a managed callback.
    public static bool EnvelopeFade(int mixer, int input, bool fadeIn, bool reverse = false)
    {
        var start = fadeIn ? 0f : 1f;
        if (!fadeIn || reverse)
        {
            float current = 0;
            if (BassMix.BASS_Mixer_ChannelGetEnvelopePos(input, Envelope, ref current) >= 0)
                start = current;
        }
        var length = BassApi.BASS_ChannelSeconds2Bytes(mixer, (fadeIn ? InMs : OutMs) / 1000d);
        return BassMix.BASS_Mixer_ChannelSetEnvelope(input, Envelope,
            [new BASS_MIXER_NODE(0, start), new BASS_MIXER_NODE(length, fadeIn ? 1 : 0)]);
    }

    public static void ClearEnvelope(int input) =>
        BassMix.BASS_Mixer_ChannelSetEnvelope(input, Envelope, [], 0);
}
