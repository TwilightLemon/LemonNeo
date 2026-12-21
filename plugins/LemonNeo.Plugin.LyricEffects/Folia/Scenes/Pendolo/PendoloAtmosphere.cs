using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

internal readonly record struct PendoloStar(float Nx, float Ny, float Radius, float Depth, float Phase, float Speed, int Kind, float Alpha);

internal static class PendoloSky
{
    public static PendoloStar[] Background(int seed)
    {
        const int count = 78;
        var stars = new PendoloStar[count];
        for (var i = 0; i < count; i++)
        {
            var key = seed + i * 131 + 17;
            var hx = FoliaMath.Hash(key, 1);
            var hy = FoliaMath.Hash(key, 2);
            var hd = FoliaMath.Hash(key, 3);
            var hk = FoliaMath.Hash(key, 4);
            var ha = FoliaMath.Hash(key, 5);
            var hs = FoliaMath.Hash(key, 6);
            var depth = 0.35f + hd * 0.65f;
            // Right-biased like the reference: the emptiness beside the lyric is where the stars live.
            var nx = i % 5 < 3 ? 0.43f + hx * 0.55f : 0.025f + hx * 0.94f;
            var ny = 0.035f + hy * 0.93f;
            var kind = i < 5 ? 2 : hk < 0.60f ? 0 : hk < 0.82f ? 1 : hk < 0.91f ? 2 : 3;
            var radius = kind switch
            {
                2 => 1.55f + depth * 1.45f,
                1 => 0.95f + depth * 1.35f,
                3 => 0.7f + depth * 0.8f,
                _ => 0.55f + depth * 1.15f
            };
            var alpha = kind switch
            {
                2 => 0.64f + ha * 0.26f,
                1 => 0.46f + ha * 0.30f,
                3 => 0.22f + ha * 0.20f,
                _ => 0.26f + ha * 0.38f
            };
            stars[i] = new PendoloStar(nx, ny, radius, depth, ha * FoliaMath.Tau, 0.45f + hs * 1.55f, kind, alpha);
        }

        return stars;
    }

    public static PendoloStar[] Glass(int seed)
    {
        const int count = 40;
        var stars = new PendoloStar[count];
        for (var i = 0; i < count; i++)
        {
            var key = seed + i * 173 + 409;
            var angle = FoliaMath.Hash(key, 1) * FoliaMath.Tau;
            var reach = MathF.Sqrt(FoliaMath.Hash(key, 2)) * 0.84f;
            var hd = FoliaMath.Hash(key, 3);
            var hk = FoliaMath.Hash(key, 4);
            var ha = FoliaMath.Hash(key, 5);
            var hs = FoliaMath.Hash(key, 6);
            var depth = 0.3f + hd * 0.7f;
            var kind = i < 4 ? 2 : hk < 0.74f ? 0 : hk < 0.92f ? 1 : 3;
            var radius = kind switch
            {
                2 => 1.5f + depth * 1.2f,
                1 => 0.9f + depth * 1.0f,
                3 => 0.65f + depth * 0.6f,
                _ => 0.5f + depth * 0.9f
            };
            var alpha = kind switch
            {
                2 => 0.56f + ha * 0.28f,
                1 => 0.40f + ha * 0.28f,
                3 => 0.20f + ha * 0.18f,
                _ => 0.22f + ha * 0.34f
            };
            stars[i] = new PendoloStar(MathF.Cos(angle) * reach, MathF.Sin(angle) * reach, radius, depth, ha * FoliaMath.Tau,
                0.4f + hs * 1.4f, kind, alpha);
        }

        return stars;
    }

    public static PendoloStar[] Motes(int seed)
    {
        const int count = 30;
        var motes = new PendoloStar[count];
        for (var i = 0; i < count; i++)
        {
            var key = seed + i * 211 + 977;
            var hx = FoliaMath.Hash(key, 1);
            var hy = FoliaMath.Hash(key, 2);
            var hd = FoliaMath.Hash(key, 3);
            var ha = FoliaMath.Hash(key, 4);
            var hs = FoliaMath.Hash(key, 5);
            var depth = 0.3f + hd * 0.7f;
            var nx = i % 4 == 0 ? 0.06f + hx * 0.7f : 0.48f + hx * 0.48f;
            motes[i] = new PendoloStar(nx, hy, 0.7f + depth * 1.15f, depth, ha * FoliaMath.Tau, 0.5f + hs * 1.2f,
                i % 7 == 0 ? 1 : 0, 0.22f + ha * 0.28f);
        }

        return motes;
    }
}

internal sealed partial class PendoloArt
{
    private static readonly (float X, float Y)[] SkyA =
    [
        (-0.47f, -0.30f), (-0.31f, -0.45f), (-0.11f, -0.37f), (-0.03f, -0.17f), (-0.20f, -0.04f), (-0.37f, -0.12f)
    ];

    private static readonly (int A, int B)[] SkyEdgesA = [(0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 0), (2, 5)];

    private static readonly (float X, float Y)[] SkyB =
    [
        (0.24f, 0.06f), (0.44f, 0.19f), (0.37f, 0.40f), (0.15f, 0.45f), (0.02f, 0.29f), (0.20f, 0.24f)
    ];

    private static readonly (int A, int B)[] SkyEdgesB = [(0, 1), (1, 2), (2, 3), (3, 4), (4, 0), (0, 5), (5, 3)];

    private PendoloStar[] _stars = [];
    private PendoloStar[] _glassStars = [];
    private PendoloStar[] _motes = [];

    private void BuildAtmosphere(int seed)
    {
        _stars = PendoloSky.Background(seed);
        _glassStars = PendoloSky.Glass(seed);
        _motes = PendoloSky.Motes(seed);
    }

    // ---------------------------------------------------------------- backdrop

    private void PaintBackdrop(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var w = _layout.W;
        var h = _layout.H;
        var light = pal.Light;
        var t = motion.Time;
        var reduce = frame.ReduceMotion;
        var energy = beat.Energy;

        // Themed veil over the app's artwork mesh: deep ink for dark themes, warm paper for light ones.
        using (var wash = new SKPaint { IsAntialias = true })
        {
            if (light)
            {
                wash.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                    [
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Paper, pal.Accent, 0.10f), 0.44f),
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Paper, pal.Gold, 0.10f), 0.54f),
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Paper, pal.Shade, 0.18f), 0.66f)
                    ], [0f, 0.52f, 1f], SKShaderTileMode.Clamp);
            }
            else
            {
                wash.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                    [
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Shade, pal.Accent, 0.14f), 0.64f),
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Shade, pal.Paper, 0.10f), 0.50f),
                        PendoloDraw.Alpha(FoliaMath.Mix(pal.Shade, pal.Accent, 0.08f), 0.76f)
                    ], [0f, 0.50f, 1f], SKShaderTileMode.Clamp);
            }

            canvas.DrawRect(0, 0, w, h, wash);
        }

        // Soft light pools: warm gold around the hub, cool sky upper right, rose low, accent upper left.
        var hx = _layout.CenterX + motion.DriftX;
        var hy = _layout.CenterY + motion.DriftY;
        FoliaDraw.Radial(canvas, hx, hy, _layout.Radius * 1.72f, FoliaMath.Mix(pal.Gold, pal.Accent, 0.40f), (light ? 0.08f : 0.085f) + energy * 0.035f, 1f);
        FoliaDraw.Radial(canvas, w * 0.82f + MathF.Sin(t * 0.11f + 1.1f) * w * 0.02f, h * 0.28f + MathF.Cos(t * 0.13f) * h * 0.035f, w * 0.44f, FoliaMath.Mix(pal.Sky, pal.Mint, 0.35f), (light ? 0.06f : 0.09f) + beat.Bass * 0.035f, 1f);
        FoliaDraw.Radial(canvas, w * 0.70f + MathF.Sin(t * 0.09f) * w * 0.025f, h * 0.94f, w * 0.38f, pal.Rose, light ? 0.045f : 0.05f + beat.Pulse * 0.02f, 1f);
        FoliaDraw.Radial(canvas, w * 0.12f, h * 0.06f, w * 0.34f, pal.Accent, light ? 0.04f : 0.055f, 1f);

        // Huge faint instrument arcs circling the wheel and reaching into the lyric side.
        var ink = pal.Ink;
        var ringSpin = reduce ? 0f : t * 1.6f;
        PendoloDraw.Arc(canvas, hx, hy, _layout.Radius * 1.62f, 0f, 360f, FoliaMath.Mix(ink, pal.Accent, 0.4f), 1f, light ? 0.16f : 0.10f);
        PendoloDraw.Arc(canvas, hx, hy, _layout.Radius * 2.04f, 204f + ringSpin, 86f, FoliaMath.Mix(ink, pal.Gold, 0.45f), 1.1f, light ? 0.15f : 0.11f);
        PendoloDraw.Arc(canvas, hx, hy, _layout.Radius * 2.04f, 28f - ringSpin * 0.7f, 42f, FoliaMath.Mix(ink, pal.Accent, 0.45f), 1f, light ? 0.12f : 0.09f);
        PendoloDraw.Arc(canvas, hx, hy, _layout.Radius * 1.84f, 12f - ringSpin * 0.5f, 46f, pal.Gold, MathF.Max(1.4f, _layout.Radius * 0.006f), (light ? 0.08f : 0.10f) + energy * 0.05f, MathF.Max(2f, _layout.Radius * 0.014f));

        PaintStars(canvas, frame, beat, motion);
        PaintDust(canvas, frame, beat, motion);
    }

    private void PaintStars(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var w = _layout.W;
        var h = _layout.H;
        var light = pal.Light;
        var reduce = frame.ReduceMotion;
        var t = motion.Time;
        var scale = FoliaMath.Clamp(_layout.MinSide / 720f, 0.6f, 1.45f);
        var energy = beat.Energy;
        var parX = motion.DriftX * 2.4f;
        var parY = motion.DriftY * 2.4f;
        var hot = PendoloInk.Hot(pal);

        foreach (var star in _stars)
        {
            var twinkle = reduce ? 0.72f : 0.40f + 0.60f * FoliaMath.Sin01(t * (0.55f + star.Speed * 0.9f) + star.Phase);
            var driftX = reduce ? 0f : MathF.Sin(t * 0.075f * star.Speed + star.Phase) * 0.012f + t * 0.0011f * star.Speed;
            var driftY = reduce ? 0f : t * 0.0020f * star.Speed;
            var x = (star.Nx + driftX) * w + parX * star.Depth;
            var y = (star.Ny - driftY) * h + parY * star.Depth;
            if (x < -8f || x > w + 8f || y < -8f || y > h + 8f) continue;
            var color = star.Kind == 1 ? pal.Gold : star.Kind == 2 ? FoliaMath.Mix(pal.Ink, pal.Sky, 0.45f) : pal.Ink;
            if (star.Kind == 3) color = FoliaMath.Mix(pal.Gold, pal.Ink, 0.5f);
            var alpha = star.Alpha * (light ? 0.66f : 1f) * (0.36f + 0.64f * twinkle) * (1f + energy * 0.22f);
            if (alpha <= 0.006f) continue;
            var radius = star.Radius * scale;
            switch (star.Kind)
            {
                case 2:
                    PendoloDraw.Sparkle(canvas, x, y, radius * 3.3f, FoliaMath.Mix(color, hot, 0.32f), alpha, core: true);
                    break;
                case 1:
                    FoliaDraw.SoftDot(canvas, x, y, MathF.Max(0.7f, radius * 0.72f), color, alpha);
                    break;
                default:
                    using (var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(color, alpha) })
                    {
                        canvas.DrawCircle(x, y, MathF.Max(0.45f, radius), paint);
                    }

                    break;
            }
        }
    }

    private void PaintDust(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var w = _layout.W;
        var h = _layout.H;
        var light = pal.Light;
        var reduce = frame.ReduceMotion;
        var t = motion.Time;
        var scale = FoliaMath.Clamp(_layout.MinSide / 720f, 0.6f, 1.45f);
        var energy = beat.Energy;
        var hot = PendoloInk.Hot(pal);
        foreach (var mote in _motes)
        {
            var x = FoliaMath.Fraction(mote.Nx + (reduce ? 0f : t * 0.0032f * mote.Speed) + MathF.Sin(t * 0.21f + mote.Phase) * 0.008f) * w;
            var y = FoliaMath.Fraction(mote.Ny - (reduce ? 0f : t * 0.013f * mote.Speed)) * h;
            var twinkle = reduce ? 0.64f : 0.30f + 0.70f * FoliaMath.Sin01(t * (0.7f + mote.Depth * 1.3f) + mote.Phase);
            var alpha = mote.Alpha * (0.34f + 0.66f * twinkle) * (1f + energy * 0.4f) * (light ? 0.62f : 1f);
            if (alpha <= 0.008f) continue;
            var color = mote.Kind == 1 ? FoliaMath.Mix(pal.Gold, hot, 0.25f + energy * 0.25f) : FoliaMath.Mix(pal.Ink, pal.Gold, 0.35f);
            var radius = mote.Radius * scale * (1f + energy * 0.12f);
            if (mote.Depth > 0.74f || mote.Kind == 1)
                FoliaDraw.SoftDot(canvas, x, y, MathF.Max(0.7f, radius * 0.85f), color, alpha);
            else
            {
                using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(color, alpha) };
                canvas.DrawCircle(x, y, MathF.Max(0.45f, radius), paint);
            }
        }
    }

    // ---------------------------------------------------------------- inside the glass

    private void PaintGlassInterior(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy,
        float gr)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var light = pal.Light;
        var reduce = frame.ReduceMotion;
        var t = motion.Time;
        var energy = beat.Energy;
        var scale = FoliaMath.Clamp(_layout.MinSide / 720f, 0.6f, 1.45f);

        // Aurora ribbons drifting inside the crystal.
        DrawRibbon(canvas, hx, hy, gr, r, t, 0, pal.Accent, light ? 0.10f : 0.15f, light);
        DrawRibbon(canvas, hx, hy, gr, r, t, 1, pal.Gold, light ? 0.08f : 0.11f, light);
        DrawRibbon(canvas, hx, hy, gr, r, t, 2, pal.Rose, light ? 0.06f : 0.10f, light);
        DrawRibbon(canvas, hx, hy, gr, r, t, 3, FoliaMath.Mix(pal.Sky, pal.Mint, 0.5f), light ? 0.07f : 0.11f, light);

        // A warm glow rising from the lower-left of the face.
        FoliaDraw.Radial(canvas, hx - gr * 0.34f, hy + gr * 0.46f, gr * 0.86f, FoliaMath.Mix(pal.Accent, pal.Gold, 0.45f),
            (light ? 0.09f : 0.11f) + energy * 0.04f, 1f);

        // Constellations etched into the glass; they sway almost imperceptibly.
        var sway = reduce ? 0.24f : 0.24f + MathF.Sin(t * 0.055f + 0.7f) * 0.045f;
        var ca = MathF.Cos(sway);
        var sa = MathF.Sin(sway);
        var lineColor = FoliaMath.Mix(pal.Ink, pal.Gold, 0.46f);
        using (var link = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(0.8f, 1.15f * scale),
            Color = PendoloDraw.Alpha(lineColor, (light ? 0.30f : 0.20f) + energy * 0.06f)
        })
        {
            DrawConstellationLinks(canvas, SkyA, SkyEdgesA, hx, hy, gr, ca, sa, link);
            DrawConstellationLinks(canvas, SkyB, SkyEdgesB, hx, hy, gr, ca, sa, link);
        }

        for (var i = 0; i < SkyA.Length; i++)
            DrawSkyNode(canvas, SkyA[i], i, 0, hx, hy, gr, ca, sa, t, reduce, scale, pal, energy);
        for (var i = 0; i < SkyB.Length; i++)
            DrawSkyNode(canvas, SkyB[i], i, 1, hx, hy, gr, ca, sa, t, reduce, scale, pal, energy);

        // Stars suspended in the glass.
        var hot = PendoloInk.Hot(pal);
        foreach (var star in _glassStars)
        {
            var twinkle = reduce ? 0.7f : 0.36f + 0.64f * FoliaMath.Sin01(t * (0.65f + star.Speed * 1.05f) + star.Phase);
            var wobble = reduce ? 0f : MathF.Sin(t * 0.17f + star.Phase) * 0.006f;
            var x = hx + (star.Nx + wobble) * gr;
            var y = hy + star.Ny * gr;
            var color = star.Kind == 1 ? pal.Gold : star.Kind == 2 ? FoliaMath.Mix(pal.Ink, pal.Sky, 0.35f) : pal.Ink;
            var alpha = star.Alpha * (0.38f + 0.62f * twinkle) * (1f + energy * 0.28f) * (light ? 0.72f : 1f);
            if (alpha <= 0.008f) continue;
            var radius = star.Radius * scale;
            if (star.Kind == 2)
                PendoloDraw.Sparkle(canvas, x, y, radius * 2.4f, FoliaMath.Mix(color, hot, 0.3f), alpha * 0.78f, core: true);
            else if (star.Kind == 1)
                FoliaDraw.SoftDot(canvas, x, y, MathF.Max(0.65f, radius * 0.7f), color, alpha);
            else
            {
                using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(color, alpha) };
                canvas.DrawCircle(x, y, MathF.Max(0.42f, radius * 0.9f), paint);
            }
        }

        // Crystal sheen: a broad highlight from the upper left and a thin crescent along the lower right.
        using (var sheen = new SKPaint { IsAntialias = true })
        {
            sheen.Shader = SKShader.CreateRadialGradient(new SKPoint(hx - gr * 0.42f, hy - gr * 0.52f), gr * 0.92f,
                [
                    PendoloDraw.Alpha(pal.Ink, light ? 0.07f : 0.09f),
                    PendoloDraw.Alpha(pal.Ink, light ? 0.025f : 0.03f),
                    PendoloDraw.Alpha(pal.Ink, 0f)
                ], [0f, 0.48f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawCircle(hx, hy, gr, sheen);
        }

        PendoloDraw.Arc(canvas, hx, hy, gr * 0.80f, -156f, 54f, PendoloInk.Hot(pal), MathF.Max(2.0f, gr * 0.020f), 0.14f + energy * 0.08f, MathF.Max(2.4f, gr * 0.030f));
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.90f, 24f, 42f, FoliaMath.Mix(pal.Gold, pal.Accent, 0.45f), MathF.Max(1.2f, gr * 0.008f), 0.16f + energy * 0.10f, MathF.Max(1.2f, gr * 0.016f));
    }

    private static void DrawRibbon(SKCanvas canvas, float hx, float hy, float gr, float r, float time, int index, SKColor color, float alpha, bool light)
    {
        var baseY = hy + (-0.37f + 0.235f * index) * r;
        var amp = r * (0.125f + 0.026f * index);
        var thick = r * (0.21f + 0.045f * index);
        var phase = index * 1.7f + time * (0.11f + index * 0.026f);
        var freq = 2.0f + index * 0.34f;
        var slope = (index - 1.35f) * 0.17f;

        float Curve(float xn, float shift)
        {
            var x = hx + xn * gr;
            var y = baseY + MathF.Sin(xn * freq + phase + shift) * amp +
                    MathF.Sin(xn * freq * 2.15f - phase * 0.8f + shift * 0.6f) * amp * 0.34f + xn * slope * r;
            return y;
        }

        using var path = new SKPath();
        const int steps = 26;
        for (var i = 0; i <= steps; i++)
        {
            var xn = -1.08f + 2.16f * i / steps;
            var x = hx + xn * gr;
            var y = Curve(xn, 0f);
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        for (var i = steps; i >= 0; i--)
        {
            var xn = -1.08f + 2.16f * i / steps;
            var x = hx + xn * gr;
            path.LineTo(x, Curve(xn, 0f) + thick + MathF.Sin(xn * freq + phase + 0.6f) * amp * 0.24f);
        }

        path.Close();
        using var paint = new SKPaint { IsAntialias = true };
        if (!light) paint.BlendMode = SKBlendMode.Screen;
        paint.Shader = SKShader.CreateLinearGradient(new SKPoint(hx - gr, 0), new SKPoint(hx + gr, 0),
            [PendoloDraw.Alpha(color, 0f), PendoloDraw.Alpha(color, alpha), PendoloDraw.Alpha(color, alpha * 0.72f), PendoloDraw.Alpha(color, 0f)],
            [0f, 0.26f, 0.72f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawPath(path, paint);
    }

    private static void DrawConstellationLinks(SKCanvas canvas, (float X, float Y)[] points, (int A, int B)[] edges, float hx, float hy, float gr,
        float ca, float sa, SKPaint paint)
    {
        foreach (var edge in edges)
        {
            var a = points[edge.A];
            var b = points[edge.B];
            var ax = a.X * gr;
            var ay = a.Y * gr;
            var bx = b.X * gr;
            var by = b.Y * gr;
            canvas.DrawLine(hx + ax * ca - ay * sa, hy + ax * sa + ay * ca, hx + bx * ca - by * sa, hy + bx * sa + by * ca, paint);
        }
    }

    private static void DrawSkyNode(SKCanvas canvas, (float X, float Y) point, int index, int group, float hx, float hy, float gr, float ca, float sa,
        float time, bool reduce, float scale, FoliaPalette pal, float energy)
    {
        var px = point.X * gr;
        var py = point.Y * gr;
        var x = hx + px * ca - py * sa;
        var y = hy + px * sa + py * ca;
        var twinkle = reduce ? 0.78f : 0.48f + 0.52f * FoliaMath.Sin01(time * (0.8f + index * 0.13f) + group * 1.7f + index * 0.6f);
        var hot = PendoloInk.Hot(pal);
        var alpha = (0.50f + 0.34f * twinkle) * (pal.Light ? 0.85f : 1f) * (1f + energy * 0.20f);
        var radius = (index % 3 == 0 ? 1.9f : 1.4f) * scale;
        if (index % 3 == 0)
        {
            PendoloDraw.Sparkle(canvas, x, y, radius * 2.4f, FoliaMath.Mix(hot, pal.Ink, 0.3f), alpha * 0.76f, core: true);
        }
        else
        {
            using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(FoliaMath.Mix(pal.Ink, hot, 0.45f), alpha) };
            canvas.DrawCircle(x, y, MathF.Max(1f, radius), paint);
        }
    }

    // ---------------------------------------------------------------- vignette

    private void PaintVignette(SKCanvas canvas, in FoliaFrame frame)
    {
        var w = _layout.W;
        var h = _layout.H;
        var pal = frame.Palette;
        var light = pal.Light;
        var shade = pal.Shade;
        using var radial = new SKPaint { IsAntialias = true };
        radial.Shader = SKShader.CreateRadialGradient(new SKPoint(w * 0.50f, h * 0.48f), MathF.Max(w, h) * 0.76f,
            [
                PendoloDraw.Alpha(shade, 0f), PendoloDraw.Alpha(shade, 0f),
                PendoloDraw.Alpha(shade, light ? 0.22f : 0.52f)
            ], [0f, 0.52f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, w, h, radial);

        using var lower = new SKPaint { IsAntialias = true };
        lower.Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * 0.72f), new SKPoint(0, h),
            [PendoloDraw.Alpha(shade, 0f), PendoloDraw.Alpha(shade, light ? 0.20f : 0.40f)], [0f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, h * 0.72f, w, h * 0.28f, lower);

        using var top = new SKPaint { IsAntialias = true };
        top.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h * 0.15f),
            [PendoloDraw.Alpha(shade, light ? 0.10f : 0.28f), PendoloDraw.Alpha(shade, 0f)], [0f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, w, h * 0.15f, top);
    }
}
