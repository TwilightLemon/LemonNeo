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
    bool HasEnded = false);
