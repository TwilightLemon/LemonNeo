using System.Collections.Immutable;

namespace LemonNeo.Core.Playback;

public enum EqFilter { Peak, LowShelf, HighShelf }
public enum CrossfeedLevel { Off, Light, Natural, Strong }
public enum CompressionMode { Off, Light, Night }

public readonly record struct EqBand(double Frequency, double Gain, double Q, EqFilter Filter = EqFilter.Peak)
{
    public const int MaximumBands = 24;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Frequency is >= 10 and <= 22000 && Gain is >= -24 and <= 24 &&
        Q is >= 0.1 and <= 20 && Enum.IsDefined(Filter);

    public static ImmutableArray<EqBand> Normalize(ImmutableArray<EqBand> bands) =>
        bands.IsDefault || bands.Length > MaximumBands || bands.Any(b => !b.IsValid) ? [] : bands;
}

public sealed record HeadphoneCorrection(string Name, ImmutableArray<EqBand> Bands, double PreampDb,
    int Strength = 100, bool Enabled = true)
{
    public HeadphoneCorrection? Normalize()
    {
        if (string.IsNullOrWhiteSpace(Name) || EqBand.Normalize(Bands).IsEmpty ||
            PreampDb is not (>= -60 and <= 24)) return null;
        return Strength is >= 0 and <= 100 ? this : this with { Strength = Math.Clamp(Strength, 0, 100) };
    }
}
