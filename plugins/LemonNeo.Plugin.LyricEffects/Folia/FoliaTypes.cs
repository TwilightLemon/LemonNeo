using Avalonia;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>One immutable animation frame. Scenes may only read this snapshot while painting.</summary>
internal readonly record struct FoliaFrame(
    LyricEffectFrame Source,
    FoliaPalette Palette,
    FoliaAudio Audio,
    double Time,
    double ElapsedMs,
    double DurationMs,
    float Progress,
    float Enter,
    float Exit,
    int Seed)
{
    public float W => (float)Source.Size.Width;
    public float H => (float)Source.Size.Height;
    public float PositionMs => (float)Source.PositionMs;
    public string Text => Source.Line.Text;
    public int Index => Source.Index;
    public bool Dark => Source.Dark;
    public bool Immersive => Source.Immersive;
    public bool ReduceMotion => Source.ReduceMotion;
    public bool Light => Palette.Light;
    public SKColor Ink => Palette.Ink;
    public SKColor Gold => Palette.Gold;
    public SKColor Accent => Palette.Accent;
    public SKColor Paper => Palette.Paper;
    public Typeface Typeface => Source.Font;
    public float FontSize => (float)Source.FontSize;
    public TextAlignment Alignment => Source.Alignment;
    public string? Translation => Source.Translation;
    public string? Romanization => Source.Romanization;
    public SKRect Bounds => SKRect.Create(W, H);
    public float MinSide => MathF.Min(W, H);
}

/// <summary>Audio-derived animation values. All are normalised to roughly 0..1.</summary>
internal readonly record struct FoliaAudio(
    float Level,
    float Bass,
    float Mid,
    float Treble,
    float Beat,
    float BeatAge,
    float Pulse,
    float WordPulse,
    bool HasSignal,
    ReadOnlyMemory<float> Bars)
{
    public static FoliaAudio Silence => new(0, 0, 0, 0, 0, 10, 0, 0, false, ReadOnlyMemory<float>.Empty);

    public float Bar(int index, float fallback = 0)
    {
        if (Bars.IsEmpty) return fallback;
        return Bars.Span[Math.Clamp(index, 0, Bars.Length - 1)];
    }

    public float BarAt(float normalized)
    {
        if (Bars.IsEmpty) return 0;
        var p = FoliaMath.Clamp01(normalized) * (Bars.Length - 1);
        var i = (int)p;
        var f = p - i;
        return FoliaMath.Lerp(Bars.Span[i], Bars.Span[Math.Min(i + 1, Bars.Length - 1)], f);
    }
}

/// <summary>Stateful, frame-clock based spectrum analysis with a light onset detector.</summary>
internal sealed class FoliaAudioAnalyzer
{
    private const int BarCount = 36;
    private float _fastBass;
    private float _slowBass;
    private float _previousBass;
    private float _beat;
    private float _beatAge = 10;
    private float _pulse;
    private double _lastPosition = double.NaN;

    public void Reset()
    {
        _fastBass = _slowBass = _previousBass = _beat = _pulse = 0;
        _beatAge = 10;
        _lastPosition = double.NaN;
    }

    public FoliaAudio Analyze(ReadOnlySpan<float> spectrum, in LyricEffectFrame source)
    {
        var position = source.PositionMs;
        double dt;
        if (double.IsNaN(_lastPosition) || position < _lastPosition - 20 || position - _lastPosition > 350)
        {
            if (double.IsNaN(_lastPosition) || Math.Abs(position - _lastPosition) > 350)
            {
                _fastBass = _slowBass = _previousBass = 0;
                _beat = 0;
                _beatAge = 10;
                _pulse = 0;
            }

            dt = 1d / 60d;
        }
        else
        {
            dt = Math.Clamp((position - _lastPosition) / 1000d, 1d / 240d, .12d);
        }

        _lastPosition = position;
        var seconds = (float)dt;

        var bars = spectrum.Length > 0 ? spectrum.ToArray() : [];
        for (var i = 0; i < bars.Length; i++)
            bars[i] = float.IsFinite(bars[i]) ? Math.Clamp(bars[i], 0, 1) : 0;

        float bass = 0, mid = 0, treble = 0, level = 0;
        var hasSignal = false;
        if (bars.Length > 0)
        {
            var third = Math.Max(1, bars.Length / 3);
            bass = Average(bars, 0, third);
            mid = Average(bars, third, Math.Min(bars.Length, third * 2));
            treble = Average(bars, Math.Min(bars.Length, third * 2), bars.Length);
            level = Average(bars, 0, bars.Length);
            hasSignal = level > .002f;
        }

        if (hasSignal)
        {
            var rise = bass - _previousBass;
            _previousBass = bass;
            _fastBass += (bass - _fastBass) * (1 - MathF.Exp(-seconds / .045f));
            _slowBass += (bass - _slowBass) * (1 - MathF.Exp(-seconds / .55f));
            _pulse = MathF.Max(_pulse * MathF.Exp(-seconds * 2.4f), bass);
            _beatAge += seconds;
            _beat *= MathF.Exp(-seconds * 4.8f);
            var kick = MathF.Max(rise, _fastBass - _slowBass);
            if (kick > .075f && bass > .18f && _beatAge > .21f)
            {
                _beat = MathF.Max(_beat, FoliaMath.Clamp01(.42f + kick * 2.8f + bass * .32f));
                _beatAge = 0;
            }
        }
        else
        {
            _previousBass = _fastBass = _slowBass = _pulse = 0;
            _beat *= MathF.Exp(-seconds * 4.8f);
            _beatAge += seconds;
            _pulse *= MathF.Exp(-seconds * 2.4f);
        }

        // A lyric word onset is a reliable musical accent even before FFT data arrives.
        var wordPulse = 0f;
        var words = source.Line.Words;
        if (words is { Count: > 0 })
        {
            foreach (var word in words)
            {
                if (word.StartTimeMs > position) break;
                var age = (float)((position - word.StartTimeMs) / 1000d);
                wordPulse = MathF.Max(wordPulse, FoliaMath.Pulse(age, 5.2f));
            }
        }
        else if (source.LineStartTimeMs is { } start)
        {
            var age = (float)((position - start) / 1000d);
            wordPulse = FoliaMath.Pulse(age, 4.2f);
        }

        return new FoliaAudio(level, bass, mid, treble, _beat, _beatAge, _pulse, wordPulse, hasSignal,
            bars.Length == 0 ? ReadOnlyMemory<float>.Empty : bars);
    }

    private static float Average(float[] bars, int from, int to)
    {
        if (to <= from) return 0;
        var total = 0f;
        for (var i = from; i < to; i++) total += bars[i];
        return Math.Clamp(total / (to - from), 0, 1);
    }
}

/// <summary>Per-frame paint work produced by a scene. It must not mutate shared scene state.</summary>
internal abstract class FoliaArt : IDisposable
{
    public abstract void Paint(SKCanvas canvas, in FoliaFrame frame);

    public virtual void Dispose()
    {
    }
}

/// <summary>A lyric scene rebuilt from folia-major's visual language. Prepare runs on the UI thread, Paint on the renderer.</summary>
internal interface IFoliaScene : IDisposable
{
    FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets);
}
