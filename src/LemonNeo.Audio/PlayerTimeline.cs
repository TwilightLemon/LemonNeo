namespace LemonNeo.Audio;

public enum PlayerState
{
    Stopped,
    Playing,
    Paused
}

public sealed record PlayerTimeline(
    TimeSpan Position,
    TimeSpan? Duration,
    bool HasEnded = false,
    // Output consumed since this PCM stream started or was repositioned, independent of tempo.
    TimeSpan? OutputPosition = null);
