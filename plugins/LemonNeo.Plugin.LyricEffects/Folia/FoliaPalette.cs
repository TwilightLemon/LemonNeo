using System.Runtime.InteropServices;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>A theme + artwork derived palette. The typographic scenes use Ink for unsung text and Gold for lit text.</summary>
internal sealed class FoliaPalette
{
    public required SKColor Paper { get; init; }
    public required SKColor Ink { get; init; }
    public required SKColor InkSoft { get; init; }
    public required SKColor Accent { get; init; }
    public required SKColor Gold { get; init; }
    public required SKColor Rose { get; init; }
    public required SKColor Sky { get; init; }
    public required SKColor Mint { get; init; }
    public required SKColor Shade { get; init; }
    public required SKColor Warm { get; init; }
    public required bool Light { get; init; }
    public required SKColor[] Swatches { get; init; }
}

/// <summary>Caches palette extraction per theme and artwork so scene frames never decode images.</summary>
internal sealed class FoliaPaletteProvider
{
    private readonly record struct Key(
        bool Dark, uint Ink, uint Accent, uint Canvas, int ArtworkLength, int ArtworkHash);

    private Key _key;
    private bool _valid;
    private FoliaPalette _palette = null!;

    public FoliaPalette Get(in LyricEffectFrame source)
    {
        var data = source.ArtworkData;
        var artworkHash = HashArtwork(data);
        var key = new Key(source.Dark, ToUInt32(source.Ink), ToUInt32(source.Accent), ToUInt32(source.Canvas),
            data.Length, artworkHash);
        if (_valid && key == _key) return _palette;
        _key = key;
        _valid = true;
        _palette = Build(source, artworkHash == 0 ? [] : ArtworkSwatches(data, source.Dark));
        return _palette;
    }

    private static FoliaPalette Build(in LyricEffectFrame source, SKColor[] art)
    {
        var dark = source.Dark;
        var ink = ToSk(source.Ink);
        if (ink.Alpha < 160) ink = dark ? new SKColor(242, 245, 255) : new SKColor(24, 32, 46);
        ink = FoliaMath.Opaque(ink);
        var inkLuma = FoliaMath.Luma(ink);
        if (dark && inkLuma < .55f) ink = new SKColor(242, 245, 255);
        if (!dark && inkLuma > .45f) ink = new SKColor(24, 32, 46);

        var canvas = ToSk(source.Canvas);
        if (canvas.Alpha < 160) canvas = dark ? new SKColor(15, 20, 34) : new SKColor(243, 241, 234);
        canvas = FoliaMath.Opaque(canvas);
        var paper = dark
            ? FoliaMath.Mix(canvas, new SKColor(7, 11, 22), .38f)
            : FoliaMath.Mix(canvas, new SKColor(251, 249, 244), .30f);

        var accent = ToSk(source.Accent);
        if (accent.Alpha < 160 || FoliaMath.Saturation(accent) < .12f)
            accent = dark ? new SKColor(224, 178, 102) : new SKColor(154, 96, 42);
        var (ah, aS, aL) = FoliaMath.ToHsl(accent);
        accent = dark
            ? FoliaMath.FromHsl(ah, FoliaMath.Clamp(aS, .36f, .74f), FoliaMath.Clamp(aL, .64f, .78f))
            : FoliaMath.FromHsl(ah, FoliaMath.Clamp(aS, .30f, .66f), FoliaMath.Clamp(aL, .34f, .46f));

        var seeded = art.Length > 0;
        if (seeded)
        {
            var (mh, ms, ml) = FoliaMath.ToHsl(art[0]);
            accent = FoliaMath.Mix(accent, FoliaMath.FromHsl(mh, FoliaMath.Clamp(ms, .40f, .7f),
                dark ? FoliaMath.Clamp(ml, .64f, .78f) : FoliaMath.Clamp(ml, .34f, .46f)), .32f);
        }

        var (gh, gS, gL) = FoliaMath.ToHsl(accent);
        var gold = dark
            ? FoliaMath.FromHsl(gh + 8, FoliaMath.Clamp(gS * .86f, .38f, .72f), FoliaMath.Clamp(gL + .06f, .72f, .84f))
            : FoliaMath.FromHsl(gh + 8, FoliaMath.Clamp(gS, .42f, .68f), FoliaMath.Clamp(gL - .04f, .30f, .42f));
        var warm = dark ? new SKColor(255, 213, 150) : new SKColor(160, 92, 34);
        gold = FoliaMath.Mix(gold, warm, .20f);

        SKColor Decor(int index, float degrees, float saturation, float lightness)
        {
            if (art.Length > index)
            {
                var (h, s, l) = FoliaMath.ToHsl(art[index]);
                return FoliaMath.FromHsl(h, saturation, lightness);
            }

            var (h0, _, _) = FoliaMath.ToHsl(accent);
            return FoliaMath.FromHsl(h0 + degrees, saturation, lightness);
        }

        var decorS = dark ? .56f : .42f;
        var decorL = dark ? .66f : .42f;
        var rose = Decor(1, 52, decorS, decorL);
        var sky = Decor(2, -62, decorS, decorL);
        var mint = Decor(3, 148, decorS, decorL);
        var shade = dark ? new SKColor(4, 8, 18) : new SKColor(253, 251, 246);
        return new FoliaPalette
        {
            Paper = paper,
            Ink = ink,
            InkSoft = FoliaMath.Mix(ink, paper, .34f),
            Accent = accent,
            Gold = gold,
            Rose = rose,
            Sky = sky,
            Mint = mint,
            Shade = shade,
            Warm = warm,
            Light = !dark,
            Swatches = [accent, gold, rose, sky, mint]
        };
    }

    private static SKColor[] ArtworkSwatches(ReadOnlyMemory<byte> data, bool dark)
    {
        if (data.IsEmpty) return [];
        using var bitmap = SKBitmap.Decode(data.Span);
        if (bitmap is null || bitmap.Width < 2 || bitmap.Height < 2) return [];
        const int bins = 12;
        var weight = new float[bins];
        var red = new float[bins];
        var green = new float[bins];
        var blue = new float[bins];
        const int samples = 28;
        for (var y = 0; y < samples; y++)
        for (var x = 0; x < samples; x++)
        {
            var pixel = bitmap.GetPixel((int)((x + .5f) * bitmap.Width / samples),
                (int)((y + .5f) * bitmap.Height / samples));
            if (pixel.Alpha < 96) continue;
            var color = pixel.WithAlpha(255);
            var (h, s, l) = FoliaMath.ToHsl(color);
            if (s < .18f || l < .12f || l > .90f) continue;
            var w = s * (.35f + .65f * (1 - MathF.Abs(l - .5f) * 1.6f));
            var bin = Math.Clamp((int)(h / 360f * bins), 0, bins - 1);
            weight[bin] += w;
            red[bin] += color.Red * w;
            green[bin] += color.Green * w;
            blue[bin] += color.Blue * w;
        }

        var order = Enumerable.Range(0, bins).Where(i => weight[i] > 0.001f)
            .OrderByDescending(i => weight[i]).ToArray();
        var result = new List<SKColor>(3);
        var chosen = new List<int>();
        foreach (var bin in order)
        {
            if (chosen.Any(c => Math.Min(Math.Abs(c - bin), bins - Math.Abs(c - bin)) < 2)) continue;
            var w = weight[bin];
            var average = new SKColor((byte)(red[bin] / w), (byte)(green[bin] / w), (byte)(blue[bin] / w));
            var (h, s, l) = FoliaMath.ToHsl(average);
            result.Add(FoliaMath.FromHsl(h, FoliaMath.Clamp(s * 1.05f, .42f, .72f),
                dark ? FoliaMath.Clamp(l, .58f, .72f) : FoliaMath.Clamp(l, .38f, .48f)));
            chosen.Add(bin);
            if (result.Count == 3) break;
        }

        return result.ToArray();
    }

    private static int HashArtwork(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty) return 0;
        if (!MemoryMarshal.TryGetArray(data, out var segment) || segment.Array is null) return data.Length;
        var span = segment.Array.AsSpan(segment.Offset, segment.Count);
        unchecked
        {
            uint hash = 2166136261u;
            hash = (hash ^ (uint)span.Length) * 16777619u;
            var step = Math.Max(1, span.Length / 96);
            for (var i = 0; i < span.Length; i += step) hash = (hash ^ span[i]) * 16777619u;
            hash = (hash ^ span[^1]) * 16777619u;
            return (int)hash;
        }
    }

    private static SKColor ToSk(Color color) => new(color.R, color.G, color.B, color.A);

    private static uint ToUInt32(Color color) => ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
}
