using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>
/// Shared atmosphere for the typographic scenes: a quiet themed veil, drifting oversized geometry, fine orbits,
/// floating dust and light washes. It gives every scene the same folia-major stage language without any assets.
/// </summary>
internal static class FoliaDecor
{
    public static void Paint(SKCanvas canvas, in FoliaFrame frame, float strength = 1f, int variant = 0,
        float veil = .46f, bool dust = true, bool shapes = true)
    {
        if (frame.ReduceMotion) strength *= .55f;
        var w = frame.W;
        var h = frame.H;
        var min = frame.MinSide;
        var palette = frame.Palette;
        var time = (float)(frame.Time * (frame.ReduceMotion ? .25 : 1));
        var bass = frame.Audio.HasSignal ? frame.Audio.Bass : frame.Audio.WordPulse * .4f;
        var treble = frame.Audio.HasSignal ? frame.Audio.Treble : 0;

        // A wash keeps text contrast stable over the animated artwork mesh behind the stage.
        if (veil > 0)
        {
            using var wash = new SKPaint { IsAntialias = true };
            if (!frame.Immersive)
            {
                // The split page shows the mesh background next to the lyric column; fade the wash at the edges
                // so it reads as stage light rather than a hard rectangle.
                var centre = (frame.Light ? .52f : .64f) * veil;
                wash.Shader = SKShader.CreateRadialGradient(new SKPoint(w * .5f, h * .48f), MathF.Max(w * .78f, h * .92f),
                    [
                        FoliaMath.WithAlpha(palette.Paper, centre),
                        FoliaMath.WithAlpha(palette.Paper, centre * .72f), FoliaMath.WithAlpha(palette.Paper, 0)
                    ], [0, .52f, 1], SKShaderTileMode.Clamp);
            }
            else if (frame.Light)
            {
                wash.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                    [FoliaMath.WithAlpha(palette.Paper, .34f * veil), FoliaMath.WithAlpha(palette.Paper, .58f * veil)],
                    [0, 1], SKShaderTileMode.Clamp);
            }
            else
            {
                wash.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                    [
                        FoliaMath.WithAlpha(palette.Paper, .16f * veil),
                        FoliaMath.WithAlpha(palette.Paper, .50f * veil),
                        FoliaMath.WithAlpha(palette.Paper, .34f * veil)
                    ], [0, .55f, 1], SKShaderTileMode.Clamp);
            }

            canvas.DrawRect(0, 0, w, h, wash);
        }

        // Soft coloured light pools drift almost imperceptibly behind everything.
        LightPool(canvas, w, h, .16f + .05f * MathF.Sin(time * .11f), .20f + .04f * MathF.Cos(time * .13f),
            .52f * min, palette.Rose, .10f + .05f * bass, strength);
        LightPool(canvas, w, h, .86f + .05f * MathF.Cos(time * .09f), .78f + .04f * MathF.Sin(time * .10f),
            .50f * min, palette.Sky, .09f + .05f * bass, strength);
        LightPool(canvas, w, h, .52f + .06f * MathF.Sin(time * .07f + 1.3f), .46f + .03f * MathF.Cos(time * .12f),
            .46f * min, palette.Accent, .055f + .07f * bass, strength);
        LightPool(canvas, w, h, .10f + .04f * MathF.Cos(time * .08f), .94f, .38f * min, palette.Mint,
            .065f + .04f * treble, strength);

        var seed = frame.Seed * 131 + variant * 7919 + 17;
        if (shapes) PaintShapes(canvas, frame, seed, strength, time, bass);
        PaintOrbits(canvas, frame, seed + 131, strength, time);
        if (dust) PaintDust(canvas, frame, seed + 211, strength, time, treble);
        PaintVignette(canvas, frame, strength);
    }

    /// <summary>A soft radial shade behind the main typography. Scenes call this right before drawing text.</summary>
    public static void TextBackdrop(SKCanvas canvas, in FoliaFrame frame, float cx, float cy, float rx, float ry,
        float alpha = .45f)
    {
        if (alpha <= 0) return;
        var color = frame.Light ? FoliaMath.WithAlpha(frame.Palette.Paper, alpha) : FoliaMath.WithAlpha(frame.Palette.Shade, alpha);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(1, MathF.Max(.1f, ry / MathF.Max(1, rx)));
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), rx,
            [color, FoliaMath.WithAlpha(color, .55f), FoliaMath.WithAlpha(color, 0)], [0, .55f, 1],
            SKShaderTileMode.Clamp);
        canvas.DrawCircle(0, 0, rx, paint);
        canvas.Restore();
    }

    private static void LightPool(SKCanvas canvas, float w, float h, float nx, float ny, float radius,
        SKColor color, float alpha, float strength)
    {
        alpha = FoliaMath.Clamp01(alpha * strength);
        if (alpha <= .002f) return;
        var cx = nx * w;
        var cy = ny * h;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(cx, cy), radius,
            [FoliaMath.WithAlpha(color, alpha), FoliaMath.WithAlpha(color, alpha * .55f), FoliaMath.WithAlpha(color, 0)],
            [0, .42f, 1], SKShaderTileMode.Clamp);
        canvas.DrawCircle(cx, cy, radius, paint);
    }

    private static void PaintShapes(SKCanvas canvas, in FoliaFrame frame, int seed, float strength, float time,
        float bass)
    {
        var w = frame.W;
        var h = frame.H;
        var min = frame.MinSide;
        var p = frame.Palette;
        var count = frame.ReduceMotion ? 7 : 13;
        for (var i = 0; i < count; i++)
        {
            var kind = i % 6;
            var hx = FoliaMath.Hash(seed + i * 37, 1);
            var hy = FoliaMath.Hash(seed + i * 37, 2);
            // A permuted 4×4 grid keeps the shapes spread around the stage rather than clumping in one corner.
            var cell = (i * 7 + 3) % 16;
            var nx = ((cell % 4) + .10f + hx * .80f) / 4f;
            var ny = ((cell / 4) + .10f + hy * .80f) / 4f;
            var size = min * (.050f + FoliaMath.Hash(seed + i * 37, 3) * .15f);
            var phase = FoliaMath.Hash(seed + i * 37, 4) * FoliaMath.Tau;
            var speed = .10f + FoliaMath.Hash(seed + i * 37, 5) * .27f;
            var driftX = MathF.Sin(time * speed + phase) * size * .36f;
            var driftY = MathF.Cos(time * speed * .83f + phase * 1.31f) * size * .30f;
            var cx = nx * w + driftX;
            var cy = ny * h + driftY;
            var rotation = phase + time * speed * .42f;
            var tint = p.Swatches[(i + 1) % p.Swatches.Length];
            var fillAlpha = (frame.Light ? .07f : .085f) * strength * (.7f + bass * .8f);
            var strokeAlpha = (frame.Light ? .12f : .16f) * strength;
            var scale = 1 + .035f * MathF.Sin(time * speed * 1.1f + i);
            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.RotateDegrees(rotation * 180f / MathF.PI);
            canvas.Scale(scale, scale);
            switch (kind)
            {
                case 0:
                    DrawCross(canvas, size, tint, fillAlpha, strokeAlpha);
                    break;
                case 1:
                    DrawTriangle(canvas, size, tint, fillAlpha, strokeAlpha);
                    break;
                case 2:
                    DrawRing(canvas, size, tint, strokeAlpha * .72f);
                    break;
                case 3:
                    DrawQuad(canvas, size, tint, fillAlpha * .65f, strokeAlpha);
                    break;
                case 4:
                    DrawStar(canvas, size, tint, strokeAlpha);
                    break;
                default:
                    DrawCurve(canvas, size, tint, strokeAlpha);
                    break;
            }

            canvas.Restore();
        }
    }

    private static void PaintOrbits(SKCanvas canvas, in FoliaFrame frame, int seed, float strength, float time)
    {
        var min = frame.MinSide;
        var p = frame.Palette;
        using var glow = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.15f,
            Color = FoliaMath.WithAlpha(p.Accent, (frame.Light ? .12f : .16f) * strength)
        };
        using var faint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = .9f,
            Color = FoliaMath.WithAlpha(p.Ink, (frame.Light ? .05f : .065f) * strength)
        };
        var firstHash = FoliaMath.Hash(seed, 11);
        var cx = frame.W * (.24f + firstHash * .52f);
        var cy = frame.H * (.22f + FoliaMath.Hash(seed, 12) * .5f);
        var r0 = min * (.34f + FoliaMath.Hash(seed, 13) * .20f);
        var sweep = 140 + FoliaMath.Hash(seed, 14) * 150;
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(time * 4.2f + firstHash * 360);
        using var arc = new SKPath();
        arc.AddArc(new SKRect(-r0, -r0, r0, r0), 0, sweep);
        canvas.DrawPath(arc, faint);
        using var arc2 = new SKPath();
        arc2.AddArc(new SKRect(-r0 * 1.09f, -r0 * 1.09f, r0 * 1.09f, r0 * 1.09f), sweep * .45f, sweep * .55f);
        canvas.DrawPath(arc2, glow);
        canvas.Restore();
        var cx2 = frame.W * (.78f - firstHash * .2f);
        var cy2 = frame.H * (.76f - FoliaMath.Hash(seed, 15) * .25f);
        canvas.DrawCircle(cx2, cy2, min * .12f, faint);
        canvas.DrawCircle(cx2, cy2, min * .155f, faint);
    }

    private static void PaintDust(SKCanvas canvas, in FoliaFrame frame, int seed, float strength, float time,
        float treble)
    {
        var p = frame.Palette;
        var count = frame.ReduceMotion ? 20 : 58;
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            var nx = FoliaMath.Hash(seed + i * 53, 1);
            var ny = FoliaMath.Hash(seed + i * 53, 2);
            var depth = .35f + FoliaMath.Hash(seed + i * 53, 3) * .65f;
            var speed = (.012f + FoliaMath.Hash(seed + i * 53, 4) * .035f) * depth;
            var x = FoliaMath.Fraction(nx + time * speed * .7f + MathF.Sin(time * .23f + i) * .004f) * frame.W;
            var y = FoliaMath.Fraction(ny - time * speed + MathF.Cos(time * .19f + i * 1.7f) * .004f) * frame.H;
            var twinkle = .45f + .55f * FoliaMath.Sin01(time * (.7f + depth * 1.4f) + i * 2.13f);
            var radius = (.55f + depth * 1.5f) * frame.MinSide / 720f;
            var tint = i % 7 == 0 ? p.Gold : i % 5 == 0 ? p.Sky : p.Ink;
            var alpha = (.16f + .5f * twinkle * depth + treble * .25f) * strength;
            paint.Color = FoliaMath.WithAlpha(tint, alpha);
            canvas.DrawCircle(x, y, radius, paint);
            if (depth > .82f && twinkle > .72f)
            {
                using var halo = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(tint, alpha * .22f),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, radius * 2.6f)
                };
                canvas.DrawCircle(x, y, radius * 1.7f, halo);
            }
        }
    }

    private static void PaintVignette(SKCanvas canvas, in FoliaFrame frame, float strength)
    {
        var w = frame.W;
        var h = frame.H;
        var shade = frame.Palette.Shade;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(w * .5f, h * .48f), MathF.Max(w, h) * .74f,
            [
                FoliaMath.WithAlpha(shade, 0), FoliaMath.WithAlpha(shade, 0),
                FoliaMath.WithAlpha(shade, frame.Light ? .26f * strength : .52f * strength)
            ], [0, .5f, 1], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, w, h, paint);
        using var lower = new SKPaint { IsAntialias = true };
        lower.Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * .72f), new SKPoint(0, h),
            [FoliaMath.WithAlpha(shade, 0), FoliaMath.WithAlpha(shade, frame.Light ? .22f * strength : .42f * strength)],
            [0, 1], SKShaderTileMode.Clamp);
        canvas.DrawRect(0, h * .72f, w, h * .28f, lower);
    }

    private static void DrawCross(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        var arm = size * .32f;
        using var path = new SKPath();
        path.AddRect(new SKRect(-arm, -size, arm, size));
        path.AddRect(new SKRect(-size, -arm, size, arm));
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawPath(path, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f,
            Color = FoliaMath.WithAlpha(tint, strokeAlpha)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawTriangle(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        using var path = new SKPath();
        path.MoveTo(-size * .86f, size * .70f);
        path.LineTo(size * .92f, size * .22f);
        path.LineTo(-size * .18f, -size * .82f);
        path.Close();
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawPath(path, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.05f,
            Color = FoliaMath.WithAlpha(tint, strokeAlpha)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawRing(SKCanvas canvas, float size, SKColor tint, float alpha)
    {
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.15f,
            Color = FoliaMath.WithAlpha(tint, alpha)
        };
        canvas.DrawCircle(0, 0, size * .82f, stroke);
        using var inner = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = .8f,
            Color = FoliaMath.WithAlpha(tint, alpha * .5f)
        };
        canvas.DrawCircle(0, 0, size * .58f, inner);
    }

    private static void DrawQuad(SKCanvas canvas, float size, SKColor tint, float fillAlpha, float strokeAlpha)
    {
        using var path = new SKPath();
        path.MoveTo(-size * .9f, -size * .62f);
        path.LineTo(size * .72f, -size * .86f);
        path.LineTo(size * .94f, size * .66f);
        path.LineTo(-size * .70f, size * .9f);
        path.Close();
        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha)
        };
        canvas.DrawPath(path, fill);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.05f,
            Color = FoliaMath.WithAlpha(tint, strokeAlpha)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawStar(SKCanvas canvas, float size, SKColor tint, float alpha)
    {
        using var path = new SKPath();
        for (var i = 0; i < 8; i++)
        {
            var radius = i % 2 == 0 ? size * .9f : size * .36f;
            var angle = i * MathF.PI / 4 - MathF.PI / 2;
            var point = new SKPoint(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
            if (i == 0) path.MoveTo(point);
            else path.LineTo(point);
        }

        path.Close();
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f,
            Color = FoliaMath.WithAlpha(tint, alpha)
        };
        canvas.DrawPath(path, stroke);
    }

    private static void DrawCurve(SKCanvas canvas, float size, SKColor tint, float alpha)
    {
        using var path = new SKPath();
        path.MoveTo(-size, size * .35f);
        path.CubicTo(-size * .55f, -size * 1.1f, -size * .12f, size * 1.0f, size * .22f, 0);
        path.CubicTo(size * .48f, -size * .72f, size * .85f, -size * .25f, size, -size * .5f);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f,
            StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(tint, alpha)
        };
        canvas.DrawPath(path, stroke);
    }
}
