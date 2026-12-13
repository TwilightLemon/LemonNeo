using System.Collections.Immutable;

namespace LemonNeo.Core.Playback;

/// <summary>Playback speed and equalizer gains in dB, ordered by BandFrequencies.</summary>
public sealed record DecodeProfile
{
    public const double MinimumSpeed = 0.5;
    public const double MaximumSpeed = 2;
    public static ImmutableArray<int> BandFrequencies { get; } =
        [25, 40, 63, 100, 160, 250, 400, 630, 1000, 1600, 2500, 4000, 6300, 10000, 16000];
    public static ImmutableArray<double> Flat { get; } = ImmutableArray.Create(new double[BandFrequencies.Length]);
    public double Speed { get; init; } = 1;
    public ImmutableArray<double> Gains { get; init; } = Flat;

    public bool Parametric { get; init; }
    public ImmutableArray<EqBand> Bands { get; init; } = [];
    public bool AutoPreamp { get; init; } = true;
    public double PreampDb { get; init; }
    public int WidthPercent { get; init; } = 100;
    public CrossfeedLevel Crossfeed { get; init; }
    public CompressionMode Compression { get; init; }

    // Resolved for the active output, never copied into playlists or EQ presets.
    [System.Text.Json.Serialization.JsonIgnore]
    public HeadphoneCorrection? Correction { get; init; }

    public DecodeProfile Normalize()
    {
        var bands = EqBand.Normalize(Bands);
        return this with
        {
            Speed = double.IsFinite(Speed) ? Math.Clamp(Speed, MinimumSpeed, MaximumSpeed) : 1,
            Gains = NormalizeGains(Gains),
            Bands = bands,
            Parametric = Parametric && !bands.IsEmpty,
            PreampDb = double.IsFinite(PreampDb) ? Math.Clamp(PreampDb, -30, 12) : 0,
            WidthPercent = Math.Clamp(WidthPercent, 0, 150),
            Crossfeed = Enum.IsDefined(Crossfeed) ? Crossfeed : CrossfeedLevel.Off,
            Compression = Enum.IsDefined(Compression) ? Compression : CompressionMode.Off,
            Correction = Correction?.Normalize()
        };
    }

    private static ImmutableArray<double> NormalizeGains(ImmutableArray<double> gains)
    {
        if (gains.IsDefault || gains.Length != BandFrequencies.Length) return Flat;
        if (gains.All(gain => gain is >= -12 and <= 12)) return gains;
        return [.. gains.Select(gain => double.IsFinite(gain) ? Math.Clamp(gain, -12, 12) : 0)];
    }
}
