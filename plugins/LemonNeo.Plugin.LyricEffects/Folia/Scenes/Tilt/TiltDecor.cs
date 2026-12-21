using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tilt;

/// <summary>
/// Stage language for 倾诉 / Tilt: a soft dark (or paper) wash over the shared mesh, big pale geometric shapes pushed
/// to the outer thirds, hand-drawn cloud doodles, drifting dust and arcs, plus the signature rising steam curls,
/// warm halo behind the first glyph, sparkles and a delicate progress hairline. Everything is procedural, palette
/// driven and deterministic from the document seed; reduced motion freezes all ambient drift.
/// </summary>
internal static class TiltDecor
{
    private enum ShapeKind { Cross, Ring, SoftCircle, Triangle, Star, Cloud }

    private readonly record struct ShapeSlot(ShapeKind Kind, float NX, float NY, float SizeH, float RotDeg,
        float Swatch, float Drift, float Speed);

    // Outer-third slots echo the folia Tilt preview: two big crosses and a ring upper right, a star and triangle
    // lower right, a tilted cross and soft circles lower centre, a ring far lower left and two cloud doodles.
    private static readonly ShapeSlot[] Slots =
    [
        new(ShapeKind.Cross, .878f, .150f, .052f, 0f, 0f, .010f, .17f),
        new(ShapeKind.Ring, .908f, .272f, .074f, 0f, 4f, .008f, .13f),
        new(ShapeKind.Cross, .863f, .478f, .096f, 0f, 0f, .012f, .12f),
        new(ShapeKind.Triangle, .694f, .888f, .128f, -22f, 3f, .010f, .15f),
        new(ShapeKind.Star, .843f, .813f, .044f, 6f, 4f, .014f, .21f),
        new(ShapeKind.Cross, .538f, .982f, .068f, 32f, 0f, .008f, .14f),
        new(ShapeKind.SoftCircle, .360f, .952f, .070f, 0f, 2f, .007f, .11f),
        new(ShapeKind.Ring, .413f, .928f, .060f, 0f, 4f, .009f, .12f),
        new(ShapeKind.Ring, .140f, .992f, .078f, 0f, 4f, .007f, .10f),
        new(ShapeKind.SoftCircle, .083f, .650f, .020f, 0f, 0f, .009f, .17f),
        new(ShapeKind.Cloud, .083f, .790f, .074f, 0f, 0f, .012f, .13f),
        new(ShapeKind.Cloud, .765f, .700f, .037f, 4f, 0f, .014f, .19f)
    ];

    private static readonly float[] SteamPhase = [.00f, .20f, .40f, .60f, .80f];

    public static void PaintBackdrop(SKCanvas canvas, in FoliaFrame frame, in TiltComposition comp, float energy, float beat)
    {
        var w = frame.W;
        var h = frame.H;
        var p = frame.Palette;
        var light = frame.Light;
        var reduce = frame.ReduceMotion;
        var time = reduce ? 0f : (float)frame.Time;
        var seed = unchecked(frame.Seed * 131 + 7919);

        // Soft stage veil; the artwork mesh behind the stage still tints through the translucent wash.
        using (var veil = new SKPaint { IsAntialias = true })
        {
            if (light)
            {
                veil.Shader = SKShader.CreateLinearGradient(new SKPoint(w * .12f, 0), new SKPoint(w * .82f, h),
                    [
                        FoliaMath.WithAlpha(FoliaMath.Mix(p.Paper, SKColors.White, .40f), .56f),
                        FoliaMath.WithAlpha(p.Paper, .74f),
                        FoliaMath.WithAlpha(FoliaMath.Mix(p.Paper, p.Accent, .14f), .72f)
                    ], [0f, .52f, 1f], SKShaderTileMode.Clamp);
            }
            else
            {
                veil.Shader = SKShader.CreateLinearGradient(new SKPoint(w * .12f, 0), new SKPoint(w * .82f, h),
                    [
                        FoliaMath.WithAlpha(FoliaMath.Mix(p.Shade, p.Paper, .54f), .70f),
                        FoliaMath.WithAlpha(FoliaMath.Mix(p.Paper, p.Shade, .26f), .80f),
                        FoliaMath.WithAlpha(FoliaMath.Mix(p.Shade, p.Ink, .11f), .86f)
                    ], [0f, .52f, 1f], SKShaderTileMode.Clamp);
            }

            canvas.DrawRect(0, 0, w, h, veil);
        }

        // Quiet light pools: warm accent under the lyric, cool mint upper right, rose lower left.
        FoliaDraw.Radial(canvas, comp.CenterX + w * .02f, comp.CenterY, MathF.Max(w * .44f, h * .62f),
            FoliaMath.Mix(p.Ink, p.Accent, .32f), (light ? .095f : .072f) + energy * .050f, .74f);
        FoliaDraw.Radial(canvas, w * .87f, h * .19f, h * .64f, FoliaMath.Mix(p.Ink, p.Mint, .55f),
            light ? .095f : .070f, 1f);
        FoliaDraw.Radial(canvas, w * .09f, h * .88f, h * .56f, FoliaMath.Mix(p.Ink, p.Sky, .55f),
            light ? .085f : .060f, 1f);

        PaintArcs(canvas, frame, seed, time, energy);
        PaintShapes(canvas, frame, seed, time, energy, beat);
        PaintDust(canvas, frame, seed, time, energy);
        PaintVignette(canvas, frame);
    }

    private static void PaintArcs(SKCanvas canvas, in FoliaFrame frame, int seed, float time, float energy)
    {
        var w = frame.W;
        var h = frame.H;
        var p = frame.Palette;
        var light = frame.Light;
        var alpha = (light ? .13f : .15f) * (1f + energy * .25f);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
            StrokeWidth = MathF.Max(1f, h * .0015f),
            Color = FoliaMath.WithAlpha(FoliaMath.Mix(p.Ink, p.Accent, .35f), alpha)
        };
        using var faint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
            StrokeWidth = MathF.Max(.8f, h * .0011f),
            Color = FoliaMath.WithAlpha(p.Ink, alpha * .55f)
        };

        canvas.Save();
        canvas.Translate(w * (.19f + (FoliaMath.Hash(seed, 21) - .5f) * .05f), h * .34f);
        canvas.RotateDegrees(time * 6f + 18f);
        var r0 = h * .30f;
        using (var arc = new SKPath())
        {
            arc.AddArc(new SKRect(-r0, -r0, r0, r0), 12f, 112f);
            canvas.DrawPath(arc, stroke);
        }

        using (var arc2 = new SKPath())
        {
            var r1 = r0 * 1.13f;
            arc2.AddArc(new SKRect(-r1, -r1, r1, r1), 148f, 64f);
            canvas.DrawPath(arc2, faint);
        }

        canvas.Restore();

        canvas.Save();
        canvas.Translate(w * .82f, h * (.79f + (FoliaMath.Hash(seed, 22) - .5f) * .04f));
        canvas.RotateDegrees(-time * 4.5f - 24f);
        var r2 = h * .25f;
        using (var arc3 = new SKPath())
        {
            arc3.AddArc(new SKRect(-r2, -r2, r2, r2), 200f, 86f);
            canvas.DrawPath(arc3, faint);
        }

        canvas.Restore();
    }

    private static void PaintShapes(SKCanvas canvas, in FoliaFrame frame, int seed, float time, float energy, float beat)
    {
        var w = frame.W;
        var h = frame.H;
        var p = frame.Palette;
        var light = frame.Light;
        var reduce = frame.ReduceMotion;

        for (var i = 0; i < Slots.Length; i++)
        {
            var slot = Slots[i];
            var baseSeed = seed + i * 37;
            var jx = (FoliaMath.Hash(baseSeed, 1) - .5f) * .034f;
            var jy = (FoliaMath.Hash(baseSeed, 2) - .5f) * .030f;
            var size = h * slot.SizeH * (.88f + FoliaMath.Hash(baseSeed, 3) * .24f);
            var phase = FoliaMath.Hash(baseSeed, 4) * FoliaMath.Tau;
            var rot = slot.RotDeg + (FoliaMath.Hash(baseSeed, 5) - .5f) * 22f;
            var cx = w * (slot.NX + jx);
            var cy = h * (slot.NY + jy);
            if (!reduce)
            {
                cx += MathF.Sin(time * slot.Speed + phase) * h * slot.Drift;
                cy += MathF.Cos(time * slot.Speed * .83f + phase * 1.3f) * h * slot.Drift * .8f;
                rot += MathF.Sin(time * slot.Speed * .7f + phase) * 4f;
            }

            var tint = FoliaMath.Mix(p.Ink, p.Swatches[(int)slot.Swatch % p.Swatches.Length], .34f);
            var fillAlpha = (light ? .075f : .085f) * (.80f + FoliaMath.Hash(baseSeed, 6) * .40f) * (1f + energy * .35f);
            var strokeAlpha = (light ? .16f : .17f) * (.80f + FoliaMath.Hash(baseSeed, 7) * .40f) * (1f + energy * .25f);
            var scale = 1f + beat * .035f + energy * .025f;

            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.RotateDegrees(rot);
            canvas.Scale(scale, scale);
            switch (slot.Kind)
            {
                case ShapeKind.Cross:
                    DrawCross(canvas, size, tint, fillAlpha * 1.25f, strokeAlpha);
                    break;
                case ShapeKind.Ring:
                    DrawRing(canvas, size, tint, strokeAlpha * .88f);
                    break;
                case ShapeKind.SoftCircle:
                    DrawSoftCircle(canvas, size, tint, fillAlpha * 1.25f);
                    break;
                case ShapeKind.Triangle:
                    DrawTriangle(canvas, size, tint, fillAlpha * .82f, strokeAlpha * .55f);
                    break;
                case ShapeKind.Star:
                    DrawStar(canvas, size, tint, strokeAlpha * 1.05f);
                    break;
                default:
                    DrawCloud(canvas, size, tint, fillAlpha, strokeAlpha * .92f);
                    break;
            }

            canvas.Restore();
        }
    }

    private static void DrawCross(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        var arm = size * .34f;
        using var path = new SKPath();
        path.MoveTo(-arm, -size);
        path.LineTo(arm, -size);
        path.LineTo(arm, -arm);
        path.LineTo(size, -arm);
        path.LineTo(size, arm);
        path.LineTo(arm, arm);
        path.LineTo(arm, size);
        path.LineTo(-arm, size);
        path.LineTo(-arm, arm);
        path.LineTo(-size, arm);
        path.LineTo(-size, -arm);
        path.LineTo(-arm, -arm);
        path.Close();
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawPath(path, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
            StrokeWidth = MathF.Max(.8f, size * .014f), Color = FoliaMath.WithAlpha(tint, strokeAlpha * .55f)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawRing(SKCanvas canvas, float size, SKColor tint, float alpha)
    {
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.9f, size * .022f),
            Color = FoliaMath.WithAlpha(tint, alpha)
        };
        canvas.DrawCircle(0, 0, size, stroke);
    }

    private static void DrawSoftCircle(SKCanvas canvas, float size, SKColor tint, float fillAlpha)
    {
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawCircle(0, 0, size, fill);
    }

    private static void DrawTriangle(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        using var path = new SKPath();
        path.MoveTo(-size * .86f, size * .78f);
        path.LineTo(size * 1.02f, size * .30f);
        path.LineTo(size * .10f, -size * .96f);
        path.Close();
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawPath(path, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
            StrokeWidth = MathF.Max(.8f, size * .012f), Color = FoliaMath.WithAlpha(tint, strokeAlpha)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawStar(SKCanvas canvas, float size, SKColor tint, float alpha)
    {
        using var path = new SKPath();
        for (var i = 0; i < 10; i++)
        {
            var radius = i % 2 == 0 ? size : size * .44f;
            var angle = i * MathF.PI / 5f - MathF.PI / 2f;
            var x = MathF.Cos(angle) * radius;
            var y = MathF.Sin(angle) * radius;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        path.Close();
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
            StrokeWidth = MathF.Max(1f, size * .038f), Color = FoliaMath.WithAlpha(tint, alpha)
        };
        canvas.DrawPath(path, stroke);
    }

    // A hand-drawn "breath" cloud: an open, bumped outline with three short dashes trailing off its lower left.
    private static void DrawCloud(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round, StrokeWidth = MathF.Max(1f, size * .036f),
            Color = FoliaMath.WithAlpha(tint, strokeAlpha)
        };
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha * .55f)
        };
        using var path = new SKPath();
        path.MoveTo(-.52f * size, .10f * size);
        path.CubicTo(-.92f * size, -.24f * size, -.72f * size, -.80f * size, -.18f * size, -.68f * size);
        path.CubicTo(.06f * size, -1.06f * size, .70f * size, -.92f * size, .64f * size, -.44f * size);
        path.CubicTo(1.08f * size, -.50f * size, 1.18f * size, .10f * size, .80f * size, .36f * size);
        path.CubicTo(.60f * size, .64f * size, .12f * size, .56f * size, -.12f * size, .40f * size);
        path.CubicTo(-.36f * size, .48f * size, -.52f * size, .34f * size, -.52f * size, .10f * size);

        // Close the loop softly so the doodle can hold a whisper of fill without looking like a solid icon.
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);

        for (var i = 0; i < 3; i++)
        {
            var ox = -1.04f * size + i * .21f * size;
            var oy = .42f * size + i * .16f * size;
            canvas.DrawLine(ox, oy, ox + .34f * size, oy - .24f * size, stroke);
        }
    }

    private static void PaintDust(SKCanvas canvas, in FoliaFrame frame, int seed, float time, float energy)
    {
        var w = frame.W;
        var h = frame.H;
        var p = frame.Palette;
        var light = frame.Light;
        var reduce = frame.ReduceMotion;
        var treble = frame.Audio.HasSignal ? frame.Audio.Treble : 0f;
        var count = reduce ? 16 : 28;
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            var s = seed + i * 53;
            var nx = FoliaMath.Hash(s, 1);
            var ny = FoliaMath.Hash(s, 2);
            var depth = .35f + FoliaMath.Hash(s, 3) * .65f;
            var speed = (.010f + FoliaMath.Hash(s, 4) * .028f) * depth;
            var x = FoliaMath.Fraction(nx + time * speed * .7f + MathF.Sin(time * .23f + i) * .004f) * w;
            var y = FoliaMath.Fraction(ny - time * speed + MathF.Cos(time * .19f + i * 1.7f) * .004f) * h;
            var twinkle = .45f + .55f * FoliaMath.Sin01(time * (.7f + depth * 1.4f) + i * 2.13f);
            var radius = (.55f + depth * 1.6f) * frame.MinSide / 720f;
            var tint = i % 7 == 0 ? p.Gold : i % 4 == 0 ? p.Accent : p.Ink;
            var alpha = ((light ? .12f : .13f) + .30f * twinkle * depth + treble * .20f) * (1f + energy * .25f);
            paint.Color = FoliaMath.WithAlpha(tint, alpha);
            canvas.DrawCircle(x, y, radius, paint);
            if (depth > .80f && twinkle > .70f)
            {
                using var halo = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(tint, alpha * .26f),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, radius * 2.4f)
                };
                canvas.DrawCircle(x, y, radius * 1.7f, halo);
            }
        }
    }

    private static void PaintVignette(SKCanvas canvas, in FoliaFrame frame)
    {
        var w = frame.W;
        var h = frame.H;
        var light = frame.Light;
        var shade = frame.Palette.Shade;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(w * .5f, h * .47f), MathF.Max(w, h) * .72f,
            [
                FoliaMath.WithAlpha(shade, 0f), FoliaMath.WithAlpha(shade, 0f),
                FoliaMath.WithAlpha(shade, light ? .22f : .54f)
            ], [0f, .56f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, w, h, paint);

        using var lower = new SKPaint { IsAntialias = true };
        lower.Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * .74f), new SKPoint(0, h),
            [FoliaMath.WithAlpha(shade, 0f), FoliaMath.WithAlpha(shade, light ? .26f : .44f)],
            [0f, 1f], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, h * .74f, w, h * .26f, lower);
    }

    /// <summary>
    /// Warm halo and translucent disc behind the leading glyph of the first row, drawn inside the text block's
    /// transform so it breathes and rocks with the typography. <paramref name="x"/>/<paramref name="y"/> are the
    /// first glyph centre in block coordinates.
    /// </summary>
    public static void PaintHalo(SKCanvas canvas, in FoliaFrame frame, float x, float y, float size, float energy,
        float beat, float fade, float appear, bool reduce)
    {
        if (appear <= .01f || fade <= .01f) return;
        var p = frame.Palette;
        var light = frame.Light;
        var a = appear * fade;

        FoliaDraw.Radial(canvas, 0f, 0f, MathF.Max(size * 4.2f, frame.W * .36f), FoliaMath.Mix(p.Accent, p.Gold, .42f),
            (light ? .07f : .065f + energy * .055f) * a, .62f);

        var pulse = reduce ? 0f : beat;
        var mx = x - size * .04f;
        var my = y + size * .08f;
        var r1 = size * .47f * (1f + pulse * .09f + energy * .05f);
        // A soft moon: feathered glow under a faint disc and hairline ring, so it reads as light rather than a coin.
        FoliaDraw.Radial(canvas, mx, my, size * .90f, FoliaMath.Mix(p.Ink, p.Accent, .30f),
            (light ? .20f : .17f + energy * .03f) * a, 1f);
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Color = FoliaMath.WithAlpha(FoliaMath.Mix(p.Ink, p.Accent, .16f), (light ? .10f : .060f + energy * .025f) * a)
        };
        canvas.DrawCircle(mx, my, r1, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1f, size * .011f),
            Color = FoliaMath.WithAlpha(p.Ink, (light ? .17f : .13f) * a)
        };
        canvas.DrawCircle(mx, my, r1, stroke);
    }

    /// <summary>Five steam curls rising from above the first row, swaying, thinning and dissolving as they climb.</summary>
    public static void PaintSteam(SKCanvas canvas, in FoliaFrame frame, float anchorX, float anchorY, float size,
        float spread, float energy, float fade, float appear)
    {
        if (appear <= .01f || fade <= .01f) return;
        var p = frame.Palette;
        var light = frame.Light;
        var reduce = frame.ReduceMotion;
        var time = reduce ? 0f : (float)frame.Time;
        var seed = unchecked(frame.Seed * 131 + 7919);
        var a = appear * fade * (light ? .78f : 1f);
        var color = light
            ? FoliaMath.Mix(p.Ink, p.Accent, .32f)
            : FoliaMath.Mix(p.Ink, p.Gold, .32f);
        var rise = size * (reduce ? .34f : 1.00f);
        var maxSpan = MathF.Max(size * .30f, anchorY - size * .10f);
        var spanScale = MathF.Min(1f, maxSpan / (size * 1.86f));
        rise *= spanScale;
        var maxAlpha = (light ? .32f : .56f) * (.85f + energy * .35f) * a;
        if (maxAlpha <= .005f) return;

        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < 5; i++)
            {
                var s = seed + i * 29;
                var h1 = FoliaMath.Hash(s, 1);
                var h2 = FoliaMath.Hash(s, 2);
                var h3 = FoliaMath.Hash(s, 3);
                var h4 = FoliaMath.Hash(s, 4);
                var life = reduce
                    ? .16f + .46f * ((i + .5f) / 5f)
                    : FoliaMath.Fraction(time * (.138f + h4 * .016f) + SteamPhase[i] + h1 * .05f);
                var env = reduce
                    ? .82f
                    : FoliaMath.Smooth(FoliaMath.Clamp01(life / .20f)) * (1f - FoliaMath.Smooth(FoliaMath.Clamp01((life - .58f) / .42f)));
                if (env <= .015f) continue;

                var x0 = anchorX + (i - 2f) * spread * .225f + (h1 - .5f) * spread * .10f;
                if (!reduce) x0 += MathF.Sin(time * .62f + i * 1.7f) * size * .036f;
                var yBottom = anchorY - size * .04f - life * rise;
                var length = size * (.60f + .24f * h2) * spanScale;
                var yTop = yBottom - length;
                var amp = size * (.042f + .028f * h3) * (.78f + .38f * env + energy * .32f);
                var sway = time * (.56f + .22f * h4) + i * 1.31f;

                using var path = new SKPath();
                const int segments = 7;
                var px = 0f;
                var py = 0f;
                for (var k = 0; k <= segments; k++)
                {
                    var t = k / (float)segments;
                    var x = x0 + MathF.Sin(t * FoliaMath.Tau * 1.32f + sway) * amp * (.30f + .70f * t) +
                            t * t * size * .055f * (h3 - .5f) * 2f;
                    var y = yBottom - t * length;
                    if (k == 0)
                    {
                        path.MoveTo(x, y);
                    }
                    else
                    {
                        var mx = (px + x) * .5f;
                        var my = (py + y) * .5f;
                        path.QuadTo(px, py, mx, my);
                        if (k == segments) path.LineTo(x, y);
                    }

                    px = x;
                    py = y;
                }

                var alphaTop = maxAlpha * env * (pass == 0 ? .26f : .92f);
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    StrokeWidth = size * (pass == 0 ? .060f : .0175f),
                    Shader = SKShader.CreateLinearGradient(new SKPoint(0, yTop), new SKPoint(0, yBottom),
                        [
                            FoliaMath.WithAlpha(color, alphaTop * .04f),
                            FoliaMath.WithAlpha(color, alphaTop * .42f),
                            FoliaMath.WithAlpha(color, alphaTop * .95f)
                        ], [0f, .44f, 1f], SKShaderTileMode.Clamp)
                };
                if (pass == 0) paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, size * .034f);
                canvas.DrawPath(path, paint);
            }
        }
    }

    /// <summary>A few four-point glints around the block that flash with the beat and treble.</summary>
    public static void PaintSparkles(SKCanvas canvas, in FoliaFrame frame, in TiltComposition comp, float energy,
        float beat, float fade, float appear, bool reduce)
    {
        if (fade <= .01f || appear <= .01f) return;
        var p = frame.Palette;
        var light = frame.Light;
        var time = reduce ? 0f : (float)frame.Time;
        var seed = unchecked(frame.Seed * 131 + 7919);
        var size = comp.Size;
        var blockW = MathF.Max(1f, comp.BlockRight - comp.BlockLeft);
        var blockH = MathF.Max(1f, comp.BlockBottom - comp.BlockTop);

        for (var i = 0; i < 4; i++)
        {
            var s = seed + 900 + i * 71;
            float anchorX;
            float anchorY;
            switch (i)
            {
                case 0:
                    anchorX = comp.BlockLeft - size * .34f;
                    anchorY = comp.BlockTop + blockH * .22f;
                    break;
                case 1:
                    anchorX = comp.BlockRight + size * .30f;
                    anchorY = comp.BlockTop + blockH * .64f;
                    break;
                case 2:
                    anchorX = comp.BlockLeft + blockW * .80f;
                    anchorY = comp.BlockTop - size * .26f;
                    break;
                default:
                    anchorX = comp.BlockLeft + blockW * .08f;
                    anchorY = comp.BlockBottom + size * .10f;
                    break;
            }

            var x = Math.Clamp(anchorX + (FoliaMath.Hash(s, 1) - .5f) * size * .55f, size * .55f, frame.W - size * .55f);
            var y = Math.Clamp(anchorY + (FoliaMath.Hash(s, 2) - .5f) * size * .40f, size * .55f, frame.H - size * .70f);
            var phase = FoliaMath.Hash(s, 3) * FoliaMath.Tau;
            var twinkle = reduce ? .62f : .40f + .60f * FoliaMath.Sin01(time * (1.15f + FoliaMath.Hash(s, 4) * 1.5f) + phase);
            var alpha = (light ? .42f : .46f) * twinkle * (.60f + .40f * beat + energy * .30f) * fade * appear;
            if (alpha <= .01f) continue;
            var outer = size * (.050f + .060f * FoliaMath.Hash(s, 5)) * (1f + beat * .32f + energy * .12f);
            var tint = i % 2 == 0 ? FoliaMath.Mix(p.Gold, p.Ink, .18f) : FoliaMath.Mix(p.Accent, p.Ink, .22f);
            using var path = FoliaDraw.StarPath(outer, outer * .20f, 4);
            using var paint = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, alpha)
            };
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(phase * 57.3f + time * 26f);
            canvas.DrawPath(path, paint);
            canvas.Restore();
            FoliaDraw.SoftDot(canvas, x, y, outer * .20f, FoliaMath.Mix(tint, SKColors.White, .35f), alpha * .90f);
        }
    }

    /// <summary>Delicate progress hairline under the block: Ink track, Accent/Gold fill and a travelling glint.</summary>
    public static void PaintProgress(SKCanvas canvas, in FoliaFrame frame, float y, float width, float fade,
        float energy, bool reduce)
    {
        if (width <= 2f || fade <= .01f) return;
        var p = frame.Palette;
        var light = frame.Light;
        var reveal = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs / 520d)));
        var alpha = reveal * fade;
        if (alpha <= .01f) return;
        var x = (frame.W - width) * .5f;
        var thick = MathF.Max(1.3f, frame.H * .0024f);

        FoliaDraw.Line(canvas, x, y, x + width, y, p.Ink, thick, (light ? .16f : .15f) * alpha);
        FoliaDraw.SoftDot(canvas, x, y, thick * 1.15f, p.InkSoft, .62f * alpha);
        FoliaDraw.SoftDot(canvas, x + width, y, thick * 1.15f, p.InkSoft, .40f * alpha);

        var progress = FoliaMath.Clamp01(frame.Progress);
        var filled = width * progress;
        if (filled > .8f)
        {
            FoliaDraw.GlowLine(canvas, x, y, x + filled, y, p.Accent, thick * 2.4f, (.62f + energy * .32f) * alpha);
            FoliaDraw.Line(canvas, x, y, x + filled, y, FoliaMath.Mix(p.Gold, p.Accent, .35f), thick, .96f * alpha);
            FoliaDraw.SoftDot(canvas, x + filled, y, thick * 1.9f, FoliaMath.Mix(p.Gold, SKColors.White, .22f),
                (.92f + energy * .08f) * alpha);
            if (!reduce)
            {
                var glint = FoliaMath.Fraction((float)frame.Time * .42f + frame.Index * .27f);
                FoliaDraw.SoftDot(canvas, x + filled * glint, y, thick * 1.05f, SKColors.White, .52f * alpha);
            }
        }
    }
}
