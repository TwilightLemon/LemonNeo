using System.Collections.Immutable;

namespace LemonNeo.Core.Playback;

/// <summary>Normalized coefficients shared by the mixer and the plotted frequency response.</summary>
public readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
{
    // W3C Audio EQ Cookbook. Shelf Q uses the same alpha as a peaking filter.
    public static Biquad Create(EqBand band, int rate)
    {
        var (sin, cos) = Math.SinCos(Math.Tau * band.Frequency / rate);
        var a = Math.Pow(10, band.Gain / 40);
        var alpha = sin / (2 * band.Q);
        var p = a + 1;
        var m = a - 1;
        var t = 2 * Math.Sqrt(a) * alpha;
        return band.Filter switch
        {
            EqFilter.LowShelf => Normalize(
                a * (p - m * cos + t), 2 * a * (m - p * cos), a * (p - m * cos - t),
                p + m * cos + t, -2 * (m + p * cos), p + m * cos - t),
            EqFilter.HighShelf => Normalize(
                a * (p + m * cos + t), -2 * a * (m + p * cos), a * (p + m * cos - t),
                p - m * cos + t, 2 * (m - p * cos), p - m * cos - t),
            _ => Normalize(1 + alpha * a, -2 * cos, 1 - alpha * a,
                1 + alpha / a, -2 * cos, 1 - alpha / a)
        };
    }

    private static Biquad Normalize(double b0, double b1, double b2, double a0, double a1, double a2) =>
        new(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

    internal double GainAt(double sin, double cos)
    {
        // Multiply numerator and denominator by exp(j*w) before evaluating their magnitudes.
        var x = (B0 + B2) * cos + B1;
        var y = (B0 - B2) * sin;
        var u = (1 + A2) * cos + A1;
        var v = (1 - A2) * sin;
        return 10 * Math.Log10((x * x + y * y) / (u * u + v * v));
    }
}

public sealed class EqualizerResponse
{
    public const float QualityFactor = 2.5f;
    public const int ReferenceSampleRate = 48000;
    private readonly DecodeProfile _profile;
    private readonly int _sampleRate;
    private readonly EqBand[] _bands;
    public ImmutableArray<Biquad> Filters { get; }

    public EqualizerResponse(ImmutableArray<double> gains, int sampleRate)
        : this(new DecodeProfile { Gains = gains }, sampleRate) { }

    public EqualizerResponse(DecodeProfile profile, int sampleRate)
    {
        _sampleRate = sampleRate > 0 ? sampleRate : ReferenceSampleRate;
        _profile = profile.Normalize();
        var bands = new List<EqBand>();
        if (_profile.Correction is { Enabled: true, Strength: > 0 } correction)
            foreach (var band in correction.Bands)
                bands.Add(band with { Gain = band.Gain * correction.Strength / 100 });
        if (_profile.Parametric) bands.AddRange(_profile.Bands);
        else
            for (var i = 0; i < _profile.Gains.Length; i++)
                bands.Add(new(DecodeProfile.BandFrequencies[i], _profile.Gains[i], QualityFactor));
        _bands = [.. bands.Where(b => b.Gain != 0 && b.Frequency < _sampleRate / 2d)];
        Filters = [.. _bands.Select(b => Biquad.Create(b, _sampleRate))];
    }

    public double GainAt(double frequency)
    {
        if (frequency <= 0 || frequency >= _sampleRate / 2d) return 0;
        var (sin, cos) = Math.SinCos(Math.Tau * frequency / _sampleRate);
        double gain = 0;
        foreach (var filter in Filters) gain += filter.GainAt(sin, cos);
        return gain;
    }

    public double PreampDb()
    {
        var imported = _profile.Correction is { Enabled: true } c ? c.PreampDb * c.Strength / 100 : 0;
        if (!_profile.AutoPreamp) return _profile.PreampDb + imported;

        // Include both shelf plateaus and exact centers of narrow filters. The import's preamp
        // is a recommendation for the same headroom, so don't subtract it a second time.
        var peak = 0d;
        if (_bands.Length > 0)
        {
            var nyquist = _sampleRate / 2d;
            foreach (var band in _bands) peak = Math.Max(peak, GainAt(band.Frequency));
            for (var i = 0; i <= 1024; i++)
                peak = Math.Max(peak, GainAt(Math.Pow(nyquist * .999999, i / 1024d)));
        }
        var width = 20 * Math.Log10(Math.Max(1, _profile.WidthPercent / 100d));
        return Math.Min(-peak, imported) - width;
    }
}
