using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>Responsive composition of the clockwork stage: a side-by-side wide stage or a stacked square one.</summary>
internal readonly record struct PendoloLayout(
    bool Stacked,
    float W,
    float H,
    float CenterX,
    float CenterY,
    float Radius,
    float LyricRadius,
    float TextLeft,
    float TextRight,
    float TextCenterY,
    float MaxActiveHeight,
    int MaxRows,
    float MaxWaveReach)
{
    public float TextWidth => MathF.Max(40f, TextRight - TextLeft);
    public float MinSide => MathF.Min(W, H);

    public static PendoloLayout Resolve(float w, float h)
    {
        w = MathF.Max(200f, w);
        h = MathF.Max(160f, h);
        var aspect = w / h;
        var stacked = aspect < 1.34f || w < 840f;
        if (!stacked)
        {
            // Wide: the dial bleeds off the left edge like folia's escapement wheel, the lyric lives on the right.
            var min = MathF.Min(w, h);
            var radius = min * 0.42f;
            var cx = w * 0.205f;
            var cy = h * 0.50f;
            var lyric = radius + min * 0.06f;
            var left = cx + lyric + radius * 0.085f;
            var right = w - w * 0.06f;
            if (right - left < w * 0.27f)
            {
                left = MathF.Max(w * 0.52f, right - w * 0.27f);
            }

            var reach = MathF.Max(
                MathF.Sqrt((w - cx) * (w - cx) + (h - cy) * (h - cy)),
                MathF.Sqrt((w - cx) * (w - cx) + cy * cy));
            return new PendoloLayout(false, w, h, cx, cy, radius, lyric, left, right, cy - h * 0.012f,
                h * 0.66f, 3, reach + radius * 0.12f);
        }

        // Square / portrait: the dial sits centred above, the lyric block is centred underneath.
        var r = Math.Clamp(MathF.Min(w * 0.32f, h * 0.225f), 34f, 320f);
        var ccx = w * 0.5f;
        var ccy = h * 0.058f + r;
        var lyr = r * 1.14f;
        var reachStacked = MathF.Sqrt(ccx * ccx + MathF.Max((h - ccy) * (h - ccy), ccy * ccy));
        return new PendoloLayout(true, w, h, ccx, ccy, r, lyr, w * 0.075f, w * 0.925f, h * 0.795f,
            h * 0.35f, 4, reachStacked + r * 0.12f);
    }
}

/// <summary>Fixed clockwork anchors derived from the stage layout (proportions follow folia's escapement wheel).</summary>
internal readonly record struct PendoloAnchors(
    float BalanceX,
    float BalanceY,
    float BalanceR,
    float TransX,
    float TransY,
    float TransR,
    float SecondX,
    float SecondY,
    float SecondR,
    float IdlerX,
    float IdlerY,
    float IdlerR,
    float OrbitR,
    float PlanetR,
    float GlassR)
{
    public static PendoloAnchors From(in PendoloLayout l)
    {
        var r = l.Radius;
        var balanceX = l.CenterX + r * 0.20f;
        var balanceY = l.CenterY - r * 0.75f;
        var transX = l.CenterX + r * 0.32f;
        var transY = l.CenterY + r * 0.78f;
        var secondX = l.CenterX + r * 0.68f;
        var secondY = l.CenterY + r * 0.76f;
        return new PendoloAnchors(
            balanceX, balanceY, r * 0.28f,
            transX, transY, r * 0.34f,
            secondX, secondY, r * 0.16f,
            (transX + secondX) * 0.5f + r * 0.04f, (transY + secondY) * 0.5f - r * 0.02f, r * 0.08f,
            r * 0.52f, r * 0.16f, r * 0.88f);
    }
}

/// <summary>Per-frame audio envelope and shockwave derived from the immutable Folia frame.</summary>
internal readonly record struct PendoloBeat(
    float Bass,
    float Pulse,
    float Word,
    float Beat,
    float Energy,
    float BeatAge,
    bool Signal,
    float WaveAge,
    float WaveGain,
    float WaveProgress,
    float WaveRadius,
    float WaveBand,
    float WaveStrength,
    float HaloOpacity,
    float TickLight,
    float OuterLight)
{
    public bool WaveActive => WaveProgress is >= 0f and <= 1f && WaveStrength > 0.001f;

    public static PendoloBeat Silence => new(0, 0, 0, 0, 0, 10, false, 10, 0, 2, 0, 0, 0, 0, 0, 0);

    public static PendoloBeat Resolve(in FoliaFrame frame, float radius, float maxReach)
    {
        var audio = frame.Audio;
        var reduce = frame.ReduceMotion;
        var signal = audio.HasSignal;
        var bass = signal ? FoliaMath.Clamp01(audio.Bass) : 0f;
        var word = FoliaMath.Clamp01(audio.WordPulse);
        var pulse = signal
            ? FoliaMath.Clamp01(MathF.Max(audio.Pulse, audio.Bass * 0.55f))
            : FoliaMath.Clamp01(word * 0.8f);
        var beat = signal ? FoliaMath.Clamp01(audio.Beat) : 0f;
        var energy = FoliaMath.Clamp01(pulse * 0.55f + beat * 0.45f + word * 0.35f);
        if (reduce) energy = MathF.Min(energy, 0.24f);

        var age = 10f;
        var gain = 0f;
        if (signal)
        {
            age = audio.BeatAge;
            var env = MathF.Max(beat, audio.Pulse * 0.72f);
            gain = FoliaMath.Clamp01(0.32f + 0.68f * env);
        }
        else if (word > 0.008f)
        {
            // Without FFT data a word onset still sends a wave out from the hub.
            age = -MathF.Log(MathF.Max(word, 0.001f)) / 4.2f;
            gain = FoliaMath.Clamp01(word * 1.15f);
        }

        var progress = age / PendoloBeatMath.WaveSeconds;
        var active = progress is >= 0f and <= 1f && gain > 0.02f && !reduce;
        var eased = 0.30f * progress + 0.70f * progress * progress;
        var start = radius * 0.08f;
        var waveRadius = active ? start + (maxReach - start) * eased : 0f;
        var band = radius * (0.36f + 0.16f * gain);
        var strength = active ? MathF.Pow(1f - progress, 0.8f) * MathF.Min(1.3f, 1.3f * gain) : 0f;
        var halo = active ? gain * MathF.Pow(1f - progress, 0.5f) * 0.92f : 0f;

        var tick = 0f;
        var outer = 0f;
        if (active)
        {
            var tickR = radius * 1.15f;
            var outerR = radius * 1.40f;
            if (waveRadius >= tickR)
                tick = FoliaMath.Clamp01(gain) * MathF.Exp(-(waveRadius - tickR) / (radius * 0.55f) * 1.7f);
            if (waveRadius >= outerR)
                outer = FoliaMath.Clamp01(gain) * MathF.Exp(-(waveRadius - outerR) / (radius * 0.55f) * 1.7f);
        }

        tick = MathF.Max(tick, energy * 0.34f);
        outer = MathF.Max(outer, energy * 0.22f);
        return new PendoloBeat(bass, pulse, word, beat, energy, age, signal, age, gain, progress, waveRadius, band,
            strength, halo, tick, outer);
    }

    /// <summary>The lens bell (0 outside, 1 at the crest) at a distance from the hub.</summary>
    public float Bump(float distance)
    {
        if (!WaveActive || WaveBand <= 0.01f) return 0f;
        var u = (distance - (WaveRadius - WaveBand)) / WaveBand;
        if (u <= 0f || u >= 1f) return 0f;
        var s = MathF.Sin(MathF.PI * u);
        return s * s;
    }

    /// <summary>How much the wave pushes a point at <paramref name="distance"/> outward (share of its distance).</summary>
    public float Push(float distance) => WaveActive ? 0.055f * WaveStrength * Bump(distance) : 0f;

    /// <summary>How strongly the wave lights a point at <paramref name="distance"/> (0..1).</summary>
    public float Light(float distance) => WaveActive ? MathF.Min(1f, 1.8f * WaveStrength * Bump(distance)) : 0f;
}

/// <summary>Theme-aware colour and light helpers so dark and light palettes both keep the clockwork readable.</summary>
internal static class PendoloInk
{
    /// <summary>White-hot accent used for glows and the wave front.</summary>
    public static SKColor Hot(in FoliaPalette p) => p.Light ? FoliaMath.Mix(p.Gold, p.Accent, 0.35f) : FoliaMath.Lighten(p.Gold, 0.30f);

    /// <summary>Soft glow colour (more saturated than the hot core).</summary>
    public static SKColor Glow(in FoliaPalette p) => p.Light ? FoliaMath.Mix(p.Gold, p.Accent, 0.5f) : FoliaMath.Lighten(p.Gold, 0.14f);

    public static SKColor Lit(SKColor color, in FoliaPalette p, float light) =>
        FoliaMath.Mix(color, Hot(p), FoliaMath.Clamp01(light) * 0.72f);

    public static SKColor Shadow(in FoliaPalette p, float alpha) =>
        FoliaMath.WithAlpha(p.Light ? FoliaMath.Mix(p.Paper, p.Shade, 0.30f) : p.Shade, alpha);

    public static SKColor Ink(in FoliaPalette p, float alpha) => FoliaMath.WithAlpha(p.Ink, alpha);

    public static SKColor Gold(in FoliaPalette p, float alpha) => FoliaMath.WithAlpha(p.Gold, alpha);

    /// <summary>Opaque tone of the unlit lyric; callers apply their own alpha.</summary>
    public static SKColor UnsungTone(in FoliaPalette p) => FoliaMath.Mix(p.Ink, p.InkSoft, p.Light ? 0.22f : 0.10f);

    /// <summary>The unlit lyric colour: slightly softer than pure ink, still crisp on either theme.</summary>
    public static SKColor Unsung(in FoliaPalette p) =>
        FoliaMath.WithAlpha(UnsungTone(p), p.Light ? 0.62f : 0.54f);

    /// <summary>The karaoke colour. Light themes keep the darker gold so contrast stays high.</summary>
    public static SKColor Sung(in FoliaPalette p) => p.Light ? FoliaMath.Mix(p.Gold, p.Accent, 0.18f) : FoliaMath.Lighten(p.Gold, 0.10f);

    public static SKBlendMode Additive(in FoliaPalette p) => p.Light ? SKBlendMode.SrcOver : SKBlendMode.Plus;
}

/// <summary>Reusable Skia primitives that are specific to the clockwork stage.</summary>
internal static class PendoloDraw
{
    public static SKColor Alpha(SKColor color, float alpha) => color.WithAlpha((byte)Math.Clamp((int)MathF.Round(FoliaMath.Clamp01(alpha) * 255f), 0, 255));

    /// <summary>A four-point glint with a soft core, drawn with the current blend mode.</summary>
    public static void Sparkle(SKCanvas canvas, float x, float y, float size, SKColor color, float alpha, bool core = true)
    {
        if (alpha <= 0.004f || size <= 0.2f) return;
        using var glow = new SKPaint
        {
            IsAntialias = true,
            Color = Alpha(color, alpha * 0.34f),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.6f, size * 0.42f))
        };
        if (core) canvas.DrawCircle(x, y, size * 0.62f, glow);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = MathF.Max(0.6f, size * 0.10f),
            Color = Alpha(color, alpha * 0.86f)
        };
        canvas.DrawLine(x - size, y, x + size, y, paint);
        canvas.DrawLine(x, y - size, x, y + size, paint);
        paint.StrokeWidth = MathF.Max(0.5f, size * 0.055f);
        paint.Color = Alpha(color, alpha * 0.46f);
        canvas.DrawLine(x - size * 0.5f, y - size * 0.5f, x + size * 0.5f, y + size * 0.5f, paint);
        canvas.DrawLine(x - size * 0.5f, y + size * 0.5f, x + size * 0.5f, y - size * 0.5f, paint);
        if (core)
        {
            using var dot = new SKPaint { IsAntialias = true, Color = Alpha(FoliaMath.Lighten(color, 0.45f), alpha) };
            canvas.DrawCircle(x, y, MathF.Max(0.7f, size * 0.16f), dot);
        }
    }

    /// <summary>An n-pointed star outline (used for the balance wheel's theme emblem).</summary>
    public static void Star(SKCanvas canvas, float x, float y, float outer, float inner, int points, float rotation, SKColor color,
        float alpha, float width)
    {
        if (alpha <= 0.004f || outer <= 0.5f) return;
        using var path = new SKPath();
        for (var i = 0; i < points * 2; i++)
        {
            var radius = i % 2 == 0 ? outer : inner;
            var angle = rotation + i * MathF.PI / points;
            var px = x + MathF.Cos(angle) * radius;
            var py = y + MathF.Sin(angle) * radius;
            if (i == 0) path.MoveTo(px, py);
            else path.LineTo(px, py);
        }

        path.Close();
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeJoin = SKStrokeJoin.Round,
            Color = Alpha(color, alpha)
        };
        canvas.DrawPath(path, paint);
    }

    /// <summary>A small filled diamond (hour marker / jewel accent).</summary>
    public static void Diamond(SKCanvas canvas, float x, float y, float rx, float ry, SKColor color, float alpha)
    {
        if (alpha <= 0.004f) return;
        using var path = new SKPath();
        path.MoveTo(x, y - ry);
        path.LineTo(x + rx, y);
        path.LineTo(x, y + ry);
        path.LineTo(x - rx, y);
        path.Close();
        using var paint = new SKPaint { IsAntialias = true, Color = Alpha(color, alpha) };
        canvas.DrawPath(path, paint);
    }

    /// <summary>Draws a circular arc stroke.</summary>
    public static void Arc(SKCanvas canvas, float cx, float cy, float radius, float startDeg, float sweepDeg, SKColor color,
        float width, float alpha, float blur = 0f)
    {
        if (alpha <= 0.004f || radius <= 0.5f || width <= 0.05f) return;
        using var path = new SKPath();
        path.AddArc(new SKRect(cx - radius, cy - radius, cx + radius, cy + radius), startDeg, sweepDeg);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round,
            Color = Alpha(color, alpha)
        };
        if (blur > 0.01f) paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur);
        canvas.DrawPath(path, paint);
    }
}
