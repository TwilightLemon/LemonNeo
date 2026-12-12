using System.Collections.Immutable;
using LemonNeo.Core.Playback;
using LemonNeo.Abstractions.Playback;

namespace LemonNeo.Application.Playback;

public sealed record PlaybackQueueState
{
    public int FormatVersion { get; init; } = 1;
    public ImmutableArray<PlaybackQueueItem> Items { get; init; } = [];
    public Guid? CurrentItemId { get; init; }
    public PlaybackMode Mode { get; init; }
    public ImmutableArray<Guid> ShuffleOrder { get; init; } = [];
    public int ShuffleCursor { get; init; } = -1;
    public PlaybackRequest Request { get; init; } = new();
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record PlaybackResumeState(
    Guid? ItemId = null,
    TimeSpan Position = default,
    PlaybackState Status = PlaybackState.Stopped);

public sealed record PlaybackPreferences(
    double Volume = 1,
    AudioQuality Quality = AudioQuality.Automatic,
    string? PreferredPlayerId = null)
{
    public bool PreferCachedResources { get; init; }
    public bool FadePlayback { get; init; } = true;
}

/// <summary>The resolved settings and the library scope that supplied them. Both IDs are null for global.</summary>
public sealed record ResolvedDecodeProfile(DecodeProfile Profile, Guid? PlaylistId = null, Guid? ItemId = null)
{
    public static ResolvedDecodeProfile Bypassed { get; } = new(new DecodeProfile()) { IsBypassed = true };
    public bool IsBypassed { get; private init; }
}

public sealed record EqualizerPreset(string Name, ImmutableArray<double> Gains)
{
    public ImmutableArray<EqBand> Bands { get; init; } = [];
    public bool Parametric { get; init; }
}

public static class MixerOutput
{
    public static string Key(IPlayerProvider player)
    {
        var output = (player as IAudioOutputConfigurable)?.OutputConfiguration;
        return $"{player.Id}/{output?.Backend ?? AudioOutputBackend.Default}/{output?.DeviceId}";
    }
}

public sealed record DecodePreferences
{
    public bool EffectsEnabled { get; init; } = true;
    public ImmutableDictionary<string, HeadphoneCorrection> Corrections { get; init; } =
        ImmutableDictionary<string, HeadphoneCorrection>.Empty;
    public DecodeProfile Global { get; init; } = new();
    public ImmutableArray<EqualizerPreset> Presets { get; init; } = [];
}
