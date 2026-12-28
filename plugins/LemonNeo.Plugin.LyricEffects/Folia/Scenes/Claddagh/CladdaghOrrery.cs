using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Claddagh;

/// <summary>
/// The oblique orbit the Claddagh lines ride on: a ground-plane ellipse rolled 180 degrees around its far side, tilted
/// so its near point sits in the lower right and its far point in the upper left. An angle of zero is the near point;
/// larger angles travel up the right side, over the top and around the back.
/// </summary>
internal readonly struct CladdaghOrbit
{
    public readonly float Cx;
    public readonly float Cy;
    public readonly float Rx;
    public readonly float Ry;
    public readonly float TiltDeg;
    public readonly float CosT;
    public readonly float SinT;

    public CladdaghOrbit(float cx, float cy, float rx, float tiltDeg)
    {
        Cx = cx;
        Cy = cy;
        Rx = rx;
        Ry = rx * .68f;
        TiltDeg = tiltDeg;
        var rad = tiltDeg * (MathF.PI / 180f);
        CosT = MathF.Cos(rad);
        SinT = MathF.Sin(rad);
    }

    /// <summary>Point on a concentric orbit at <paramref name="k"/> times the main radius, relative to the centre.</summary>
    public SKPoint Offset(float theta, float k = 1f)
    {
        var rawX = Rx * MathF.Sin(theta) * k;
        var rawY = Ry * MathF.Cos(theta) * k;
        return new SKPoint(rawX * CosT + rawY * SinT, -rawX * SinT + rawY * CosT);
    }

    public SKPoint Point(float theta, float k = 1f)
    {
        var p = Offset(theta, k);
        return new SKPoint(Cx + p.X, Cy + p.Y);
    }

    /// <summary>Outward unit normal of the orbit at an angle.</summary>
    public SKPoint Normal(float theta)
    {
        var nx = MathF.Sin(theta) / Rx;
        var ny = MathF.Cos(theta) / Ry;
        var x = nx * CosT + ny * SinT;
        var y = -nx * SinT + ny * CosT;
        var len = MathF.Sqrt(x * x + y * y);
        return len < 1e-5f ? new SKPoint(0, 1) : new SKPoint(x / len, y / len);
    }

    /// <summary>Screen-space tangent direction (radians) of the orbit at an angle.</summary>
    public float TangentAngle(float theta)
    {
        var dx = Rx * MathF.Cos(theta) * CosT - Ry * MathF.Sin(theta) * SinT;
        var dy = -Rx * MathF.Cos(theta) * SinT - Ry * MathF.Sin(theta) * CosT;
        return MathF.Atan2(dy, dx);
    }

    /// <summary>Unit direction of the minor axis towards the near point (the reference's glowing centre axis).</summary>
    public SKPoint NearAxis => new(SinT, CosT);

    /// <summary>Unit direction of the major axis (up-right).</summary>
    public SKPoint MajorAxis => new(CosT, -SinT);

    /// <summary>Bounding extents of the orbit scaled by <paramref name="k"/>.</summary>
    public (float X, float Y) Extents(float k = 1f)
    {
        var halfW = MathF.Sqrt(Rx * Rx * CosT * CosT + Ry * Ry * SinT * SinT) * k;
        var halfH = MathF.Sqrt(Rx * Rx * SinT * SinT + Ry * Ry * CosT * CosT) * k;
        return (halfW, halfH);
    }
}

/// <summary>Colour decisions shared by every piece of the Claddagh orrery, derived from the theme palette.</summary>
internal readonly struct CladdaghKit
{
    public readonly bool Light;
    public readonly SKColor Ink;
    public readonly SKColor InkSoft;
    public readonly SKColor Accent;
    public readonly SKColor Gold;
    public readonly SKColor Rose;
    public readonly SKColor Sky;
    public readonly SKColor Mint;
    public readonly SKColor Paper;
    public readonly SKColor Shade;
    public readonly SKColor Warm;
    public readonly SKColor Sung;
    public readonly SKColor Hot;
    public readonly SKColor Glow;
    public readonly SKColor Unsung;
    public readonly SKColor Ghost;
    public readonly SKColor Hair;
    public readonly SKColor HairStrong;

    public CladdaghKit(in FoliaPalette p)
    {
        Light = p.Light;
        Ink = p.Ink;
        InkSoft = p.InkSoft;
        Accent = p.Accent;
        Gold = p.Gold;
        Rose = p.Rose;
        Sky = p.Sky;
        Mint = p.Mint;
        Paper = p.Paper;
        Shade = p.Shade;
        Warm = p.Warm;
        Sung = Light ? FoliaMath.Mix(Accent, Gold, .32f) : FoliaMath.Lighten(FoliaMath.Mix(Gold, Warm, .34f), .18f);
        Hot = Light ? FoliaMath.Mix(Gold, Paper, .28f) : FoliaMath.Mix(Paper, Gold, .42f);
        Glow = Light ? FoliaMath.Mix(Gold, Warm, .28f) : FoliaMath.Mix(Gold, Warm, .42f);
        Unsung = FoliaMath.Mix(InkSoft, Ink, Light ? .32f : .42f);
        Ghost = FoliaMath.Mix(Unsung, Accent, Light ? .34f : .46f);
        Hair = FoliaMath.Mix(Accent, Ink, Light ? .34f : .30f);
        HairStrong = FoliaMath.Mix(Gold, Ink, Light ? .28f : .12f);
    }

    public float GlowScale => Light ? .60f : 1f;
}

/// <summary>A rail of light running along the inner guide ring that fills as the current line is sung.</summary>
internal readonly record struct CladdaghRail(bool Visible, float From, float To);

/// <summary>Per-frame immutable view of the Claddagh stage: geometry, palette and audio, already reduce-motion aware.</summary>
internal readonly struct CladdaghStage
{
    public readonly float W;
    public readonly float H;
    public readonly float U;
    public readonly float Cx;
    public readonly float Cy;
    public readonly float HubR;
    public readonly float Time;
    public readonly float Beat;
    public readonly float Bass;
    public readonly float Energy;
    public readonly float Treble;
    public readonly float SweepAngle;
    public readonly float BeatAge;
    public readonly float Progress;
    public readonly bool Reduce;
    public readonly bool Light;
    public readonly int Seed;
    public readonly CladdaghOrbit Orbit;
    public readonly CladdaghKit Kit;
    public readonly FoliaPalette Palette;
    public readonly ReadOnlyMemory<float> Bars;

    public CladdaghStage(in FoliaFrame frame)
    {
        W = frame.W;
        H = frame.H;
        U = Math.Clamp(MathF.Min(W / 1280f, H / 720f), .54f, 1.7f);
        Cx = W * .5f;
        Cy = H * .485f;
        var rx = 350f * U;
        Orbit = new CladdaghOrbit(Cx, Cy, rx, 38f);
        HubR = rx * .276f;
        Palette = frame.Palette;
        Kit = new CladdaghKit(frame.Palette);
        Light = frame.Light;
        Reduce = frame.ReduceMotion;
        Seed = frame.Seed;
        var audio = frame.Audio;
        Bars = audio.Bars;
        var bass = audio.HasSignal ? audio.Bass : audio.WordPulse * .45f;
        var beat = audio.HasSignal ? audio.Beat : audio.WordPulse * .5f;
        Bass = Reduce ? 0f : FoliaMath.Clamp01(bass);
        Beat = Reduce ? 0f : FoliaMath.Clamp01(beat);
        Treble = Reduce ? 0f : FoliaMath.Clamp01(audio.Treble);
        Energy = Reduce ? .22f : FoliaMath.Clamp01(audio.Level * .35f + bass * .40f + audio.WordPulse * .42f);
        BeatAge = audio.BeatAge;
        Time = Reduce ? 0f : (float)frame.Time;
        SweepAngle = 1.15f + Time * .52f;
        Progress = FoliaMath.Clamp01(frame.Progress);
    }
}

/// <summary>
/// Skia clockwork for Claddagh: the tilted orbit, astrolabe ticks, comet sweeps, the glass hub with its loop monogram,
/// a circular spectrum crown and the drifting orbital glints.
/// </summary>
internal static class CladdaghOrrery
{
    private const float Tau = FoliaMath.Tau;

    // ---------------------------------------------------------------- stars & backdrop particles

    public static void PaintStars(SKCanvas canvas, in CladdaghStage s)
    {
        var k = s.Kit;
        var count = s.Reduce ? 28 : 58;
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            var seed = s.Seed + i * 29;
            var hx = FoliaMath.Hash(seed, 1);
            var hy = FoliaMath.Hash(seed, 2);
            var hz = FoliaMath.Hash(seed, 3);
            var x = hx * s.W;
            var y = hy * s.H;
            var twinkle = FoliaMath.Sin01(s.Time * (.35f + hz * .95f) + i * 2.1f + hx * 6f);
            var radius = (.55f + hz * 1.3f) * s.U;
            var alpha = (.10f + .44f * twinkle * (.42f + hz * .58f)) * (s.Light ? .82f : 1f);
            var tint = i % 9 == 0 ? k.Gold : i % 5 == 0 ? k.Sky : k.Ink;
            paint.Color = FoliaMath.WithAlpha(tint, alpha);
            canvas.DrawCircle(x, y, radius, paint);
            if (hz > .9f && twinkle > .78f)
            {
                FoliaDraw.Radial(canvas, x, y, radius * 5.5f, tint, alpha * .5f);
            }
        }
    }

    // ---------------------------------------------------------------- orbit rings

    public static void PaintOrbit(SKCanvas canvas, in CladdaghStage s, in CladdaghRail rail)
    {
        var o = s.Orbit;
        var k = s.Kit;
        var time = s.Time;
        var beat = s.Beat;
        var light = s.Light;

        // wide atmospheric halo riding the orbit
        DrawEllipse(canvas, o, 1.0f, k.Glow, 7.5f * s.U, (.12f + .12f * beat + .06f * s.Bass) * k.GlowScale, 9f * s.U);
        DrawEllipse(canvas, o, 1.085f, k.Hair, 1.0f, (light ? .16f : .18f) + beat * .10f);

        // main orbit hairline
        DrawEllipse(canvas, o, 1.0f, FoliaMath.Mix(k.Hair, k.Accent, .55f), 1.35f * s.U, light ? .66f : .62f);

        // astrolabe tick bezel: 72 ticks, every sixth longer and warmer; a travelling sweep lights the ones it passes
        using (var tick = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round })
        {
            var tickRot = time * .035f;
            for (var i = 0; i < 72; i++)
            {
                var th = tickRot + i * (Tau / 72f);
                var major = i % 6 == 0;
                var delta = AngleDelta(th, s.SweepAngle);
                var lit = MathF.Exp(-(delta * delta) / .060f);
                var twinkle = .55f + .45f * FoliaMath.Sin01(time * .7f + i * 1.7f);
                var alpha = (major ? .60f : .34f) * (light ? .82f : 1f) * (.70f + .30f * twinkle) +
                            lit * (major ? .60f : .40f) + beat * (major ? .22f : .10f);
                alpha = MathF.Min(1f, alpha);
                tick.Color = major
                    ? FoliaMath.WithAlpha(FoliaMath.Mix(k.Gold, k.Accent, .40f), alpha)
                    : FoliaMath.WithAlpha(k.Hair, alpha * .78f);
                tick.StrokeWidth = (major ? 1.55f : 1.0f) * s.U;
                var r0 = major ? 1.034f : 1.046f;
                var r1 = major ? 1.086f : 1.070f;
                canvas.DrawLine(o.Point(th, r0), o.Point(th, r1), tick);
            }
        }

        // segmented outer bezel that drifts against the sweep
        using (var dash = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
                   StrokeWidth = 1.5f * s.U
               })
        {
            for (var g = 0; g < 3; g++)
            {
                for (var d = 0; d < 10; d++)
                {
                    var a0 = -time * .055f + g * (Tau / 3f) + d * .075f + .036f;
                    var a1 = a0 + .036f;
                    dash.Color = FoliaMath.WithAlpha(k.Hair, (g == 0 ? .34f : .20f) + (g == 0 ? .12f * beat : 0f));
                    canvas.DrawLine(o.Point(a0, 1.118f), o.Point(a1, 1.118f), dash);
                }
            }
        }

        // inner guide rings
        DrawEllipse(canvas, o, .860f, k.Hair, 1.05f * s.U, (light ? .24f : .24f) + beat * .08f);
        DrawEllipse(canvas, o, .560f, k.Hair, .9f * s.U, light ? .16f : .13f);
        DrawEllipse(canvas, o, .405f, k.Hair, .8f * s.U, light ? .12f : .09f);

        // dotted ring at 0.72, each fourth dot a little jewel
        using (var dot = new SKPaint { IsAntialias = true })
        {
            for (var i = 0; i < 44; i++)
            {
                var th = time * .05f + i * (Tau / 44f);
                var jewel = i % 4 == 0;
                var p = o.Point(th, .720f);
                dot.Color = jewel ? FoliaMath.WithAlpha(k.Gold, .52f + .18f * beat) : FoliaMath.WithAlpha(k.Hair, .26f);
                canvas.DrawCircle(p, (jewel ? 1.9f : 1.05f) * s.U, dot);
            }
        }

        // rotating arc accents between the guide rings
        ArcSegment(canvas, o, .720f, time * .16f + .9f, .52f, k.Gold, 1.5f * s.U, .10f, .48f, 0f);
        ArcSegment(canvas, o, .720f, time * .16f + .9f + MathF.PI, .34f, k.Accent, 1.2f * s.U, .08f, .34f, 0f);
        ArcSegment(canvas, o, .560f, -time * .22f + 2.2f, .44f, k.Sky, 1.2f * s.U, .06f, .32f, 0f);
        ArcSegment(canvas, o, .560f, -time * .22f + 2.2f + MathF.PI, .28f, k.Rose, 1.1f * s.U, .05f, .25f, 0f);
        ArcSegment(canvas, o, .945f, time * .10f + 4.1f, .30f, k.Mint, 1.1f * s.U, .05f, .26f, 0f);

        // sung rail: a glowing arc on the 0.875 ring that grows from the start of the line to the focus
        if (rail.Visible)
        {
            var a0 = MathF.Min(rail.From, rail.To);
            var a1 = MathF.Max(rail.From, rail.To);
            var span = a1 - a0;
            if (span > .02f)
            {
                if (span > 2.1f)
                {
                    a0 = a1 - 2.1f;
                    span = 2.1f;
                }

                ArcSegment(canvas, o, .875f, a0, span, k.Gold, 6.5f * s.U, .05f, .42f, 4.5f * s.U, k.GlowScale * .9f);
                ArcSegment(canvas, o, .875f, a0, span, FoliaMath.Mix(k.Gold, k.Paper, .35f), 2.4f * s.U, .18f, .95f, 0f);
                var head = o.Point(a1, .875f);
                FoliaDraw.SoftDot(canvas, head.X, head.Y, 3.6f * s.U, FoliaMath.Mix(k.Gold, k.Paper, .45f), .95f);
                DrawStar(canvas, head.X, head.Y, 8.5f * s.U, k.Paper, .85f, time * 22f);
            }
        }

        // comet sweep on the main orbit: a tapering comet with a bright head, plus a slower counter comet on the bezel
        var sweep = s.SweepAngle;
        Comet(canvas, o, 1.0f, sweep - .86f, sweep, FoliaMath.Mix(k.Gold, k.Paper, .30f), 2.8f * s.U, .92f, .10f);
        Comet(canvas, o, 1.118f, -time * .27f + 2.0f - .58f, -time * .27f + 2.0f,
            FoliaMath.Mix(k.Sky, k.Paper, .25f), 1.8f * s.U, .62f, .04f);

        // beat shockwave riding the orbit
        if (!s.Reduce && beat > .02f)
        {
            var age = Math.Clamp(s.BeatAge, 0f, .95f);
            var phase = age / .95f;
            var rk = 1.0f + .17f * FoliaMath.EaseOutCubic(phase);
            var alpha = beat * (1f - phase) * (1f - phase) * .62f;
            if (alpha > .01f)
            {
                DrawEllipse(canvas, o, rk, FoliaMath.Mix(k.Gold, k.Paper, .35f), (2.4f - 1.6f * phase) * s.U, alpha, 0f);
                DrawEllipse(canvas, o, rk, k.Glow, 6f * s.U, alpha * .55f, 4f * s.U);
            }
        }
    }

    // ---------------------------------------------------------------- centre beam

    public static void PaintBeam(SKCanvas canvas, in CladdaghStage s)
    {
        var o = s.Orbit;
        var k = s.Kit;
        var near = o.NearAxis;
        var major = o.MajorAxis;
        var half = o.Rx * (.37f + .09f * s.Beat + .06f * s.Bass);
        var c = new SKPoint(s.Cx, s.Cy);
        var a = new SKPoint(c.X - near.X * half, c.Y - near.Y * half);
        var b = new SKPoint(c.X + near.X * half, c.Y + near.Y * half);
        using (var glow = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6f * s.U,
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f * s.U)
               })
        {
            glow.Shader = SKShader.CreateLinearGradient(a, b,
                [
                    FoliaMath.WithAlpha(k.Glow, 0), FoliaMath.WithAlpha(k.Glow, .34f + .20f * s.Beat),
                    FoliaMath.WithAlpha(k.Glow, .46f + .24f * s.Beat), FoliaMath.WithAlpha(k.Glow, .34f + .20f * s.Beat),
                    FoliaMath.WithAlpha(k.Glow, 0)
                ], [0, .22f, .5f, .78f, 1], SKShaderTileMode.Clamp);
            canvas.DrawLine(a, b, glow);
        }

        using (var beam = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * s.U })
        {
            beam.Shader = SKShader.CreateLinearGradient(a, b,
                [
                    FoliaMath.WithAlpha(k.Gold, 0), FoliaMath.WithAlpha(k.Gold, .58f + .20f * s.Beat),
                    FoliaMath.WithAlpha(k.Paper, .92f), FoliaMath.WithAlpha(k.Gold, .58f + .20f * s.Beat),
                    FoliaMath.WithAlpha(k.Gold, 0)
                ], [0, .24f, .5f, .76f, 1], SKShaderTileMode.Clamp);
            canvas.DrawLine(a, b, beam);
        }

        // thin major-axis rule with tiny end caps
        var reach = o.Rx * .93f;
        var m0 = new SKPoint(c.X - major.X * reach, c.Y - major.Y * reach);
        var m1 = new SKPoint(c.X + major.X * reach, c.Y + major.Y * reach);
        using (var rule = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f * s.U })
        {
            rule.Shader = SKShader.CreateLinearGradient(m0, m1,
                [
                    FoliaMath.WithAlpha(k.Hair, 0), FoliaMath.WithAlpha(k.Hair, .26f), FoliaMath.WithAlpha(k.Hair, .26f),
                    FoliaMath.WithAlpha(k.Hair, 0)
                ], [0, .16f, .84f, 1], SKShaderTileMode.Clamp);
            canvas.DrawLine(m0, m1, rule);
        }

        using (var cap = new SKPaint { IsAntialias = true })
        {
            cap.Color = FoliaMath.WithAlpha(k.Gold, .72f);
            canvas.DrawCircle(m0, 1.7f * s.U, cap);
            canvas.DrawCircle(m1, 1.7f * s.U, cap);
            cap.Style = SKPaintStyle.Stroke;
            cap.StrokeWidth = 1f * s.U;
            cap.Color = FoliaMath.WithAlpha(k.Hair, .34f);
            canvas.DrawCircle(m0, 4.6f * s.U, cap);
            canvas.DrawCircle(m1, 4.6f * s.U, cap);
        }
    }

    // ---------------------------------------------------------------- hub

    public static void PaintHub(SKCanvas canvas, in CladdaghStage s)
    {
        var k = s.Kit;
        var r = s.HubR;
        var time = s.Time;
        var beat = s.Beat;
        var cx = s.Cx;
        var cy = s.Cy;

        // warm bloom behind the glass
        FoliaDraw.Radial(canvas, cx, cy, r * 3.1f, k.Light ? k.Glow : k.Gold, (.13f + .10f * beat + .05f * s.Bass) * k.GlowScale);
        FoliaDraw.Radial(canvas, cx, cy, r * 1.55f, k.Light ? k.Warm : k.Glow, (.16f + .12f * beat) * k.GlowScale, .86f);

        // glass disc: light pools at the upper left, deepens towards the lower right
        var g0 = k.Light ? FoliaMath.Mix(k.Paper, k.Warm, .35f) : FoliaMath.Mix(k.Paper, k.Accent, .30f);
        var g1 = k.Light ? FoliaMath.Mix(k.Paper, k.Shade, .42f) : FoliaMath.Mix(k.Paper, k.Shade, .70f);
        var g2 = k.Light ? FoliaMath.Mix(k.Shade, k.Accent, .10f) : k.Shade;
        using (var disc = new SKPaint { IsAntialias = true })
        {
            disc.Shader = SKShader.CreateRadialGradient(new SKPoint(cx - r * .36f, cy - r * .40f), r * 1.72f,
                [
                    FoliaMath.WithAlpha(g0, k.Light ? .97f : .95f), FoliaMath.WithAlpha(g1, k.Light ? .95f : .94f),
                    FoliaMath.WithAlpha(g2, .93f), FoliaMath.WithAlpha(k.Light ? k.Shade : FoliaMath.Mix(k.Shade, k.Ink, .12f), .88f)
                ], [0, .40f, .76f, 1], SKShaderTileMode.Clamp);
            canvas.DrawCircle(cx, cy, r, disc);
        }

        // reflected ember inside the lower right of the disc
        FoliaDraw.Radial(canvas, cx + r * .32f, cy + r * .36f, r * .82f, k.Light ? k.Gold : k.Warm, (.18f + .14f * beat) * k.GlowScale);

        // rim light: warm upper-left, rose lower-right
        using (var rim = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1.3f, 1.7f * s.U)
               })
        {
            rim.Shader = SKShader.CreateLinearGradient(new SKPoint(cx - r, cy - r), new SKPoint(cx + r, cy + r),
                [
                    FoliaMath.WithAlpha(FoliaMath.Mix(k.Gold, k.Paper, .45f), .92f), FoliaMath.WithAlpha(k.Accent, .42f),
                    FoliaMath.WithAlpha(k.Rose, .60f), FoliaMath.WithAlpha(k.Gold, .70f)
                ], [0, .42f, .76f, 1], SKShaderTileMode.Clamp);
            canvas.DrawCircle(cx, cy, r, rim);
        }

        DrawCircleOutline(canvas, cx, cy, r * .905f, FoliaMath.WithAlpha(k.Hair, k.Light ? .32f : .24f), 1.0f * s.U);
        DrawCircleOutline(canvas, cx, cy, r * .58f, FoliaMath.WithAlpha(k.Hair, k.Light ? .22f : .16f), .9f * s.U);
        DrawCircleOutline(canvas, cx, cy, r * .30f, FoliaMath.WithAlpha(k.Hair, k.Light ? .20f : .15f), .8f * s.U);

        // specular crescent on the upper left of the glass
        using (var spec = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.1f * s.U, StrokeCap = SKStrokeCap.Round,
                   Color = FoliaMath.WithAlpha(k.Light ? k.Paper : FoliaMath.Mix(k.Paper, k.Warm, .4f), k.Light ? .85f : .56f),
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.1f * s.U)
               })
        {
            using var path = new SKPath();
            path.AddArc(new SKRect(cx - r * .83f, cy - r * .83f, cx + r * .83f, cy + r * .83f), 198f, 58f);
            canvas.DrawPath(path, spec);
        }

        // outer gyroscope arcs around the monogram
        var gyr = time * 17f;
        ArcSegment(canvas, new CladdaghOrbit(cx, cy, r * .70f, 0f), 1f, (gyr - 108f) * MathF.PI / 180f, 1.24f,
            FoliaMath.Mix(k.Gold, k.Paper, .25f), 1.7f * s.U, .25f, .86f, 0f, .9f);
        ArcSegment(canvas, new CladdaghOrbit(cx, cy, r * .70f, 0f), 1f, (gyr - 108f + 180f) * MathF.PI / 180f, 1.24f,
            k.Accent, 1.6f * s.U, .15f, .68f, 0f, .9f);
        using (var dot = new SKPaint { IsAntialias = true })
        {
            dot.Color = FoliaMath.WithAlpha(k.Gold, .88f);
            canvas.DrawCircle(cx + MathF.Cos((gyr - 108f) * MathF.PI / 180f) * r * .70f,
                cy + MathF.Sin((gyr - 108f) * MathF.PI / 180f) * r * .70f, 2.2f * s.U, dot);
            canvas.DrawCircle(cx + MathF.Cos((gyr - 108f + 180f) * MathF.PI / 180f) * r * .70f,
                cy + MathF.Sin((gyr - 108f + 180f) * MathF.PI / 180f) * r * .70f, 2.0f * s.U, dot);
            dot.Color = FoliaMath.WithAlpha(k.Sky, .72f);
            canvas.DrawCircle(cx + MathF.Cos((-gyr + 48f) * MathF.PI / 180f) * r * .82f,
                cy + MathF.Sin((-gyr + 48f) * MathF.PI / 180f) * r * .82f, 1.6f * s.U, dot);
            canvas.DrawCircle(cx + MathF.Cos((-gyr + 48f + 180f) * MathF.PI / 180f) * r * .82f,
                cy + MathF.Sin((-gyr + 48f + 180f) * MathF.PI / 180f) * r * .82f, 1.6f * s.U, dot);
        }

        // the loop monogram: a lemniscate heart with a jewel at its crossing and three crown rays above
        PaintMonogram(canvas, s, r);

        // progress dial around the hub
        PaintDial(canvas, s, r);

        // circular spectrum crown
        PaintSpectrum(canvas, s, r);

        // beat shockwave expanding from the hub
        if (!s.Reduce && beat > .02f)
        {
            var age = Math.Clamp(s.BeatAge, 0f, .9f);
            var phase = age / .9f;
            var rr = r * (1.10f + .98f * FoliaMath.EaseOutCubic(phase));
            var alpha = beat * (1f - phase) * (1f - phase) * .66f;
            if (alpha > .01f)
            {
                DrawCircleOutline(canvas, cx, cy, rr, FoliaMath.WithAlpha(FoliaMath.Mix(k.Gold, k.Paper, .4f), alpha), (2.2f - 1.3f * phase) * s.U);
                DrawCircleOutline(canvas, cx, cy, rr, FoliaMath.WithAlpha(k.Glow, alpha * .55f), 6f * s.U, 4.5f * s.U);
            }
        }
    }

    private static void PaintMonogram(SKCanvas canvas, in CladdaghStage s, float r)
    {
        var k = s.Kit;
        var time = s.Time;
        var beat = s.Beat;
        var lean = -16f + MathF.Sin(time * .42f) * 2.6f;
        var breathe = 1f + .035f * MathF.Sin(time * .9f) + .05f * beat;
        var a = r * .74f * breathe;

        // lemniscate path
        using var loop = new SKPath();
        const int steps = 56;
        for (var i = 0; i <= steps; i++)
        {
            var t = i * (Tau / steps);
            var sin = MathF.Sin(t);
            var denom = 1f + sin * sin;
            var x = a * MathF.Cos(t) / denom;
            var y = a * sin * MathF.Cos(t) / denom;
            if (i == 0) loop.MoveTo(x, y);
            else loop.LineTo(x, y);
        }

        using (var glow = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 7f * s.U, StrokeCap = SKStrokeCap.Round,
                   StrokeJoin = SKStrokeJoin.Round,
                   Color = FoliaMath.WithAlpha(k.Glow, (.36f + .22f * beat) * k.GlowScale),
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.5f * s.U)
               })
        {
            canvas.Save();
            canvas.Translate(s.Cx, s.Cy);
            canvas.RotateDegrees(lean);
            canvas.DrawPath(loop, glow);
            canvas.Restore();
        }

        using (var line = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.25f * s.U, StrokeCap = SKStrokeCap.Round,
                   StrokeJoin = SKStrokeJoin.Round
               })
        {
            line.Shader = SKShader.CreateLinearGradient(new SKPoint(-a, -a * .5f), new SKPoint(a, a * .5f),
                [
                    FoliaMath.WithAlpha(k.Gold, .98f), FoliaMath.WithAlpha(FoliaMath.Mix(k.Gold, k.Paper, .55f), 1f),
                    FoliaMath.WithAlpha(k.Gold, .95f), FoliaMath.WithAlpha(k.Accent, .92f)
                ], [0, .34f, .68f, 1], SKShaderTileMode.Clamp);
            canvas.Save();
            canvas.Translate(s.Cx, s.Cy);
            canvas.RotateDegrees(lean);
            canvas.DrawPath(loop, line);
            canvas.Restore();
        }

        // crown rays above the loop
        using (var crown = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f * s.U, StrokeCap = SKStrokeCap.Round
               })
        {
            for (var i = -1; i <= 1; i++)
            {
                var ang = (-90f + i * 17f + lean * .35f) * MathF.PI / 180f;
                var len = r * (i == 0 ? .62f : .53f) * (1f + .08f * beat);
                var x0 = s.Cx + MathF.Cos(ang) * r * .48f;
                var y0 = s.Cy + MathF.Sin(ang) * r * .48f;
                var x1 = s.Cx + MathF.Cos(ang) * len;
                var y1 = s.Cy + MathF.Sin(ang) * len;
                crown.Color = FoliaMath.WithAlpha(k.Gold, (i == 0 ? .95f : .72f) + .05f * beat);
                canvas.DrawLine(x0, y0, x1, y1, crown);
            }
        }

        // jewel at the crossing
        var jewel = r * (.105f + .02f * beat) * (1f + .08f * MathF.Sin(time * 1.7f));
        FoliaDraw.Radial(canvas, s.Cx, s.Cy, jewel * 4.4f, k.Glow, (.42f + .3f * beat) * k.GlowScale);
        using (var star = new SKPaint { IsAntialias = true })
        {
            using var path = FoliaDraw.StarPath(jewel * 1.5f, jewel * .34f, 4);
            star.Color = FoliaMath.WithAlpha(FoliaMath.Mix(k.Paper, k.Gold, .35f), .98f);
            canvas.Save();
            canvas.Translate(s.Cx, s.Cy);
            canvas.RotateDegrees(time * 18f);
            canvas.DrawPath(path, star);
            canvas.Restore();
        }

        // two small tips glinting on the loop's outer folds
        using (var tip = new SKPaint { IsAntialias = true })
        {
            var hx = a * .64f;
            var hy = a * .07f;
            var ca = MathF.Cos(lean * MathF.PI / 180f);
            var sa = MathF.Sin(lean * MathF.PI / 180f);
            for (var side = -1; side <= 1; side += 2)
            {
                var x = s.Cx + side * hx * ca - hy * sa;
                var y = s.Cy + side * hx * sa + hy * ca;
                tip.Color = FoliaMath.WithAlpha(k.Paper, .86f);
                canvas.DrawCircle(x, y, 1.7f * s.U, tip);
                FoliaDraw.Radial(canvas, x, y, 7f * s.U, k.Glow, .34f * k.GlowScale);
            }
        }
    }

    private static void PaintDial(SKCanvas canvas, in CladdaghStage s, float r)
    {
        var k = s.Kit;
        var radius = r * .885f;
        var rect = new SKRect(s.Cx - radius, s.Cy - radius, s.Cx + radius, s.Cy + radius);
        const float start = 140f;
        const float sweep = 260f;
        using (var track = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * s.U, StrokeCap = SKStrokeCap.Round,
                   Color = FoliaMath.WithAlpha(k.Hair, k.Light ? .24f : .20f)
               })
        {
            canvas.DrawArc(rect, start, sweep, false, track);
        }

        var progress = s.Progress;
        if (progress > .002f)
        {
            using var fill = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f * s.U, StrokeCap = SKStrokeCap.Round,
                Color = FoliaMath.WithAlpha(FoliaMath.Mix(k.Gold, k.Paper, .25f), .92f),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, .6f * s.U)
            };
            canvas.DrawArc(rect, start, sweep * progress, false, fill);
            var endRad = (start + sweep * progress) * MathF.PI / 180f;
            var ex = s.Cx + MathF.Cos(endRad) * radius;
            var ey = s.Cy + MathF.Sin(endRad) * radius;
            FoliaDraw.Radial(canvas, ex, ey, 10f * s.U, k.Glow, (.5f + .2f * s.Beat) * k.GlowScale);
            using var bead = new SKPaint { IsAntialias = true };
            bead.Color = FoliaMath.WithAlpha(FoliaMath.Mix(k.Paper, k.Gold, .35f), .98f);
            canvas.DrawCircle(ex, ey, 2.6f * s.U, bead);
        }

        using var marker = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f * s.U };
        for (var i = 0; i <= 8; i++)
        {
            var ang = (start + sweep * i / 8f) * MathF.PI / 180f;
            var inner = radius - 4.6f * s.U;
            var outer = radius + 4.6f * s.U;
            marker.Color = FoliaMath.WithAlpha(k.Hair, i % 2 == 0 ? .48f : .26f);
            canvas.DrawLine(new SKPoint(s.Cx + MathF.Cos(ang) * inner, s.Cy + MathF.Sin(ang) * inner),
                new SKPoint(s.Cx + MathF.Cos(ang) * outer, s.Cy + MathF.Sin(ang) * outer), marker);
        }
    }

    private static void PaintSpectrum(SKCanvas canvas, in CladdaghStage s, float r)
    {
        var k = s.Kit;
        const int bars = 36;
        var r0 = r * 1.28f;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = 2.1f * s.U
        };
        for (var i = 0; i < bars; i++)
        {
            var band = i / (float)(bars - 1);
            var value = s.Bars.IsEmpty ? 0f : FoliaMath.Clamp01(s.Bars.Span[Math.Clamp(i, 0, s.Bars.Length - 1)]);
            var shimmer = .5f + .5f * MathF.Sin(s.Time * 1.4f + i * .9f);
            var height = s.U * (3.2f + (value * (.92f + .16f * shimmer)) * (s.Reduce ? 11f : 22f));
            // low bands are mapped around the left/bottom, high bands around the right/top: start at 140° and go clockwise
            var ang = (140f + band * 280f) * MathF.PI / 180f;
            var c = MathF.Cos(ang);
            var sn = MathF.Sin(ang);
            var x0 = s.Cx + c * r0;
            var y0 = s.Cy + sn * r0;
            var x1 = s.Cx + c * (r0 + height);
            var y1 = s.Cy + sn * (r0 + height);
            var tint = band < .34f ? FoliaMath.Mix(k.Gold, k.Accent, band * 1.6f)
                : band < .68f ? FoliaMath.Mix(k.Accent, k.Rose, (band - .34f) * 2.8f)
                : FoliaMath.Mix(k.Rose, k.Sky, (band - .68f) * 2.4f);
            paint.Color = FoliaMath.WithAlpha(tint, (.24f + .62f * value) * (s.Light ? .82f : 1f));
            canvas.DrawLine(x0, y0, x1, y1, paint);
        }
    }

    // ---------------------------------------------------------------- ambient glints & particles

    public static void PaintOrbitParticles(SKCanvas canvas, in CladdaghStage s)
    {
        var k = s.Kit;
        var o = s.Orbit;
        var time = s.Time;
        var count = s.Reduce ? 12 : 24;
        for (var i = 0; i < count; i++)
        {
            var seed = s.Seed * 13 + i * 41;
            var h1 = FoliaMath.Hash(seed, 1);
            var h2 = FoliaMath.Hash(seed, 2);
            var h3 = FoliaMath.Hash(seed, 3);
            var h4 = FoliaMath.Hash(seed, 4);
            var h5 = FoliaMath.Hash(seed, 5);
            var ring = .47f + h1 * .86f;
            var direction = h3 < .45f ? -1f : 1f;
            var speed = (.04f + h4 * .14f) * direction / (.7f + ring * .5f);
            var th = h2 * Tau + time * speed;
            var rr = ring + .015f * MathF.Sin(time * .6f + i * 1.3f);
            var p = o.Offset(th, rr);
            var x = s.Cx + p.X;
            var y = s.Cy + p.Y;
            var twinkle = .38f + .62f * FoliaMath.Sin01(time * (.55f + h5 * 1.2f) + i * 2.4f);
            var alpha = (.18f + .52f * twinkle) * (1f + .22f * s.Bass);
            var radius = (1.1f + h5 * 1.9f) * s.U;
            var tint = (i % 7) switch
            {
                0 => k.Gold,
                1 => k.Sky,
                2 => k.Accent,
                3 => k.Rose,
                4 => k.Mint,
                5 => k.Gold,
                _ => k.Paper
            };
            FoliaDraw.SoftDot(canvas, x, y, radius, tint, FoliaMath.Clamp01(alpha));
            if (i % 5 == 0 && twinkle > .62f)
            {
                DrawStar(canvas, x, y, (7f + 3f * twinkle) * s.U, FoliaMath.Mix(k.Paper, tint, .3f), .42f + .42f * twinkle,
                    time * 20f + i * 37f);
            }
        }

        // rising embers, kept away from the hub core
        var embers = s.Reduce ? 8 : 16;
        using var ember = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        for (var i = 0; i < embers; i++)
        {
            var seed = s.Seed * 17 + i * 59 + 3;
            var hx = FoliaMath.Hash(seed, 1);
            var hy = FoliaMath.Hash(seed, 2);
            var hz = FoliaMath.Hash(seed, 3);
            var x = hx * s.W + MathF.Sin(time * (.25f + hz * .3f) + i) * 16f * s.U;
            var y = FoliaMath.Fraction(hy - time * (.007f + hz * .013f)) * (s.H + 30f * s.U) - 15f * s.U;
            var tw = .35f + .65f * FoliaMath.Sin01(time * (.5f + hz) + i * 1.8f);
            var alpha = (.12f + .42f * tw) * (s.Light ? .8f : 1f);
            var radius = (.75f + hz * 1.3f) * s.U;
            ember.Color = FoliaMath.WithAlpha(i % 4 == 0 ? k.Gold : i % 3 == 0 ? k.Sky : k.Warm, alpha);
            canvas.DrawCircle(x, y, radius, ember);
        }
    }

    public static void PaintForegroundGlints(SKCanvas canvas, in CladdaghStage s)
    {
        var k = s.Kit;
        var o = s.Orbit;
        var time = s.Time;
        // four slow sparkles riding the rings, drawn over the typography for depth
        ReadOnlySpan<(float Ring, float Theta0, float Speed, float Phase, float Size)> glints =
        [
            (1.086f, .84f, .11f, .4f, 9.5f),
            (.722f, 2.62f, -.17f, 1.9f, 6.0f),
            (1.235f, 4.18f, .075f, 3.1f, 7.5f),
            (.560f, 5.36f, -.20f, 4.6f, 5.0f)
        ];
        for (var i = 0; i < glints.Length; i++)
        {
            var g = glints[i];
            var th = g.Theta0 + time * g.Speed;
            var p = o.Point(th, g.Ring);
            var tw = .30f + .70f * FoliaMath.Sin01(time * (.7f + i * .17f) + g.Phase);
            var size = g.Size * s.U * (.45f + .70f * tw) * (1f + .12f * s.Beat);
            FoliaDraw.Radial(canvas, p.X, p.Y, size * 2.9f, k.Glow, (.18f + .28f * tw) * k.GlowScale);
            DrawStar(canvas, p.X, p.Y, size, FoliaMath.Mix(k.Paper, k.Gold, .35f), .45f + .50f * tw, time * 14f + i * 31f);
        }
    }

    // ---------------------------------------------------------------- primitives

    private static float AngleDelta(float a, float b)
    {
        var d = a - b;
        d -= MathF.Round(d / Tau) * Tau;
        return MathF.Abs(d);
    }

    public static void DrawEllipse(SKCanvas canvas, in CladdaghOrbit o, float scale, SKColor color, float width, float alpha,
        float blur = 0f)
    {
        if (alpha <= .004f) return;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.1f, width),
            Color = FoliaMath.WithAlpha(color, alpha)
        };
        if (blur > .05f) paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur);
        canvas.Save();
        canvas.Translate(o.Cx, o.Cy);
        canvas.RotateDegrees(-o.TiltDeg);
        canvas.Scale(1f, o.Ry / o.Rx);
        canvas.DrawCircle(0, 0, o.Rx * scale, paint);
        canvas.Restore();
    }

    public static void DrawCircleOutline(SKCanvas canvas, float cx, float cy, float radius, SKColor color, float width,
        float blur = 0f)
    {
        if (color.Alpha == 0 || radius <= 0) return;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.1f, width), Color = color
        };
        if (blur > .05f) paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur);
        canvas.DrawCircle(cx, cy, radius, paint);
    }

    /// <summary>Stroked arc along a concentric orbit, optionally with a tapering alpha ramp and a soft glow twin.</summary>
    public static void ArcSegment(SKCanvas canvas, in CladdaghOrbit o, float ring, float from, float span, SKColor color,
        float width, float alphaFrom, float alphaTo, float blur, float glowScale = 1f)
    {
        if (span <= .0005f) return;
        var steps = Math.Clamp((int)MathF.Ceiling(span / .085f), 3, 40);
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = MathF.Max(.1f, width)
        };
        if (blur > .05f) paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur);
        var prev = o.Point(from, ring);
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (float)steps;
            var p = o.Point(from + span * t, ring);
            var alpha = FoliaMath.Lerp(alphaFrom, alphaTo, t) * glowScale;
            if (alpha > .004f)
            {
                paint.Color = FoliaMath.WithAlpha(color, alpha);
                canvas.DrawLine(prev, p, paint);
            }

            prev = p;
        }
    }

    /// <summary>A comet: tapering bright trail ending in a glowing star head.</summary>
    private static void Comet(SKCanvas canvas, in CladdaghOrbit o, float ring, float tail, float head, SKColor color,
        float width, float alpha, float length)
    {
        const int steps = 22;
        using (var trail = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.4f)
               })
        {
            var prev = o.Point(tail, ring);
            for (var i = 1; i <= steps; i++)
            {
                var t = i / (float)steps;
                var p = o.Point(tail + (head - tail) * t, ring);
                trail.StrokeWidth = width * (.35f + .75f * t);
                trail.Color = FoliaMath.WithAlpha(color, alpha * t * t * .52f);
                if (trail.Color.Alpha > 0) canvas.DrawLine(prev, p, trail);
                prev = p;
            }
        }

        using (var core = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round })
        {
            var prev = o.Point(tail, ring);
            for (var i = 1; i <= steps; i++)
            {
                var t = i / (float)steps;
                var p = o.Point(tail + (head - tail) * t, ring);
                core.StrokeWidth = width * (.25f + .55f * t);
                core.Color = FoliaMath.WithAlpha(color, alpha * t * t * 1.1f);
                if (core.Color.Alpha > 0) canvas.DrawLine(prev, p, core);
                prev = p;
            }
        }

        var hp = o.Point(head, ring);
        FoliaDraw.Radial(canvas, hp.X, hp.Y, length * 7.5f, color, alpha * .58f);
        FoliaDraw.SoftDot(canvas, hp.X, hp.Y, length * 1.25f, FoliaMath.Mix(color, SKColors.White, .35f), alpha);
        DrawStar(canvas, hp.X, hp.Y, length * 5.2f, FoliaMath.Mix(color, SKColors.White, .45f), alpha * .85f, 0f);
    }

    public static void DrawStar(SKCanvas canvas, float x, float y, float outer, SKColor color, float alpha, float rotationDeg)
    {
        if (alpha <= .01f || outer <= .1f) return;
        using var paint = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha) };
        using var path = FoliaDraw.StarPath(outer, outer * .20f, 4);
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(rotationDeg);
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }
}
