using System.Numerics;
using SkiaSharp;

namespace LemonNeo.Desktop.Controls.Backgrounds;

internal readonly record struct MeshColorLimits(Vector3 DarkMaximum, Vector3 LightMinimum)
{
    public MeshColorLimits Union(MeshColorLimits next) =>
        new(Vector3.Max(DarkMaximum, next.DarkMaximum), Vector3.Min(LightMinimum, next.LightMinimum));
}

/// <summary>Prepares both theme textures on the artwork decode thread.</summary>
internal sealed class MeshArtworkPalette
{
    private const int GridSize = 8;
    private const int SamplesPerAxis = 128;
    private readonly Accent[,] _cells = new Accent[GridSize, GridSize];
    private readonly float[] _histogram = new float[64];
    private Accent _global;
    private float _average;
    private Vector3 _maximum;
    private Vector3 _minimum = Vector3.One;

    // A conservative per-channel envelope for UI contrast. Keep sampling and texture
    // ownership here; consumers only see two colors, never the decoded artwork.
    internal MeshColorLimits Limits => new(
        Vector3.Lerp(new Vector3(47), _maximum * 255, SourceOpacity(true)),
        Vector3.Lerp(new Vector3(225), _minimum * 255, SourceOpacity(false)));

    public static MeshArtworkPalette Analyze(SKBitmap bitmap)
    {
        var palette = new MeshArtworkPalette();
        float total = 0;
        for (var y = 0; y < SamplesPerAxis; y++)
        for (var x = 0; x < SamplesPerAxis; x++)
        {
            var color = bitmap.GetPixel((int)((x + .5f) * bitmap.Width / SamplesPerAxis),
                (int)((y + .5f) * bitmap.Height / SamplesPerAxis));
            var alpha = color.Alpha / 255f;
            if (alpha == 0) continue;

            var rgb = new Vector3(color.Red, color.Green, color.Blue) / 255f;
            palette._maximum = Vector3.Max(palette._maximum, rgb);
            palette._minimum = Vector3.Min(palette._minimum, rgb);
            var luma = Vector3.Dot(rgb, new Vector3(.2126f, .7152f, .0722f));
            total += alpha;
            palette._average += luma * alpha;
            palette._histogram[(int)(luma * (palette._histogram.Length - 1))] += alpha;
            palette._global.Add(rgb, alpha);
            palette._cells[x * GridSize / SamplesPerAxis, y * GridSize / SamplesPerAxis].Add(rgb, alpha);
        }

        palette._average = total > 0 ? palette._average / total : .5f;
        return palette;
    }

    public SKImage CreateImage(SKBitmap source, bool dark)
    {
        var opacity = SourceOpacity(dark);
        if (opacity >= 1f) return SKImage.FromBitmap(source);

        // Keep sparse line art visible after the mesh blur, without tinting the whole
        // screen a single hue. The coarsely sampled colors rotate with the artwork.
        using var grid = new SKBitmap(GridSize, GridSize);
        var global = _global.Tint(dark);
        for (var y = 0; y < GridSize; y++)
        for (var x = 0; x < GridSize; x++)
        {
            var tint = Vector3.Lerp(global, _cells[x, y].Tint(dark), .75f);
            var rgb = dark ? new Vector3(5) + 42 * tint : new Vector3(255) - 30 * tint;
            grid.SetPixel(x, y, new SKColor((byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z));
        }

        using var result = new SKBitmap(source.Width, source.Height);
        using (var canvas = new SKCanvas(result))
        {
            using var backdrop = SKImage.FromBitmap(grid);
            canvas.DrawImage(backdrop, new SKRect(0, 0, source.Width, source.Height),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(opacity * 255)) };
            canvas.DrawBitmap(source, 0, 0, paint);
        }

        result.SetImmutable();
        return SKImage.FromBitmap(result);
    }

    private float SourceOpacity(bool dark)
    {
        // Measure distance from black or white in the same encoded RGB space as
        // the blend. Leave matching artwork intact, including small highlights.
        var distance = dark ? _average : 1 - _average;
        var tail = dark ? Percentile(.9f) : 1 - Percentile(.1f);
        var limit = dark ? .16f : .14f;
        var opacity = Math.Min(limit / Math.Max(limit, distance), .42f / Math.Max(.42f, tail));
        // Near the opposite extreme the original is almost entirely black/white.
        // Let the tinted backdrop take over instead of leaving a gray veil.
        var t = Math.Clamp((distance - limit) / (1 - limit), 0, 1);
        return opacity * (1 - (dark ? .7f : .88f) * t * t * (3 - 2 * t));
    }

    private float Percentile(float fraction)
    {
        var remaining = _histogram.Sum() * fraction;
        for (var i = 0; i < _histogram.Length; i++)
        {
            remaining -= _histogram[i];
            if (remaining <= 0) return (float)i / (_histogram.Length - 1);
        }
        return 1;
    }

    private struct Accent
    {
        private Vector3 _color;
        private float _weight;
        private float _coverage;

        public void Add(Vector3 rgb, float alpha)
        {
            var min = Math.Min(rgb.X, Math.Min(rgb.Y, rgb.Z));
            var max = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
            var chroma = max - min;
            _coverage += alpha;
            _color += (rgb - new Vector3(min)) * (alpha * chroma);
            _weight += alpha * chroma * chroma;
        }

        public readonly Vector3 Tint(bool dark)
        {
            if (_weight == 0) return Vector3.Zero;
            // Squared chroma favors colorful strokes over near-neutral backgrounds.
            // Regularize by area so a lone noisy pixel cannot saturate a whole cell.
            var tint = dark ? _color : new Vector3(_weight) - _color;
            return tint / (_weight + .015f * _coverage);
        }
    }
}
