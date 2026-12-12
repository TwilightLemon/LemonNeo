using System.Text.Json.Serialization;

namespace LemonNeo.Audio;

[JsonConverter(typeof(JsonStringEnumConverter<AudioOutputBackend>))]
public enum AudioOutputBackend
{
    Default,
    Wasapi,
    Asio
}

public sealed record AudioOutputDevice(string Id, string Name);

public sealed record AudioOutputConfiguration(
    AudioOutputBackend Backend = AudioOutputBackend.Default,
    string? DeviceId = null,
    int? SampleRate = null,
    bool Exclusive = false)
{
    public static AudioOutputConfiguration Normalize(AudioOutputConfiguration configuration)
    {
        if (!Enum.IsDefined(configuration.Backend)) return new AudioOutputConfiguration();
        return configuration with
        {
            DeviceId = string.IsNullOrWhiteSpace(configuration.DeviceId) ? null : configuration.DeviceId,
            SampleRate = configuration.SampleRate > 0 ? configuration.SampleRate : null,
            Exclusive = configuration.Backend == AudioOutputBackend.Wasapi && configuration.Exclusive
        };
    }
}
