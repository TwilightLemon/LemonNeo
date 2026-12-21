using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// Cached outlines of the clockwork gears. The geometry only depends on the stage size, so every path is built once
/// per layout and drawn under a cheap canvas rotation while the clock runs.
/// </summary>
internal sealed class PendoloGearKit : IDisposable
{
    private readonly List<SKPath> _paths = [];

    public PendoloGearKit(in PendoloLayout layout, in PendoloAnchors anchors)
    {
        var r = layout.Radius;
        Main = Track(Gear(r * 1.028f, 36, r * 0.030f));
        Sun = Track(Gear(r * 0.220f, 12, r * 0.017f));
        Balance = Track(Gear(anchors.BalanceR, 20, anchors.BalanceR * 0.070f));
        Trans = Track(Gear(anchors.TransR, 24, anchors.TransR * 0.064f));
        Second = Track(Gear(anchors.SecondR, 15, anchors.SecondR * 0.095f));
        Idler = Track(Gear(anchors.IdlerR, 10, anchors.IdlerR * 0.130f));
        Planet = Track(Gear(anchors.PlanetR, 14, anchors.PlanetR * 0.082f));
        Hairspring = Track(HairspringPath(anchors.BalanceR * 0.56f, anchors.BalanceR * 0.875f, 3.5f));
    }

    public SKPath Main { get; }
    public SKPath Sun { get; }
    public SKPath Balance { get; }
    public SKPath Trans { get; }
    public SKPath Second { get; }
    public SKPath Idler { get; }
    public SKPath Planet { get; }
    public SKPath Hairspring { get; }

    private SKPath Track(SKPath path)
    {
        _paths.Add(path);
        return path;
    }

    /// <summary>Trapezoidal gear teeth around a circle, matching the wireframe look of folia's escapement wheel.</summary>
    private static SKPath Gear(float outerRadius, int teeth, float depth)
    {
        var path = new SKPath();
        var innerRadius = MathF.Max(1f, outerRadius - depth);
        var pitch = FoliaMath.Tau / teeth;
        for (var i = 0; i < teeth; i++)
        {
            var baseAngle = i * pitch;
            var a0 = baseAngle - pitch * 0.22f;
            var a1 = baseAngle - pitch * 0.115f;
            var a2 = baseAngle + pitch * 0.115f;
            var a3 = baseAngle + pitch * 0.22f;
            var p0 = Polar(innerRadius, a0);
            var p1 = Polar(outerRadius, a1);
            var p2 = Polar(outerRadius, a2);
            var p3 = Polar(innerRadius, a3);
            if (i == 0) path.MoveTo(p0);
            else path.LineTo(p0);
            path.LineTo(p1);
            path.LineTo(p2);
            path.LineTo(p3);
        }

        path.Close();
        return path;
    }

    private static SKPath HairspringPath(float startRadius, float endRadius, float coils)
    {
        var path = new SKPath();
        const int steps = 180;
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var angle = t * coils * FoliaMath.Tau;
            var radius = startRadius + (endRadius - startRadius) * MathF.Pow(t, 0.9f);
            var x = radius * MathF.Cos(angle);
            var y = radius * MathF.Sin(angle);
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        return path;
    }

    private static SKPoint Polar(float radius, float angle) => new(radius * MathF.Cos(angle), radius * MathF.Sin(angle));

    public void Dispose()
    {
        // The gear outlines are used by compositor frames that may still be queued after a scene switch or line
        // change. Never dispose them eagerly; let GC finalizers release them once the art is unreachable.
    }
}

/// <summary>Wireframe clockwork drawing: thin double-stroked outlines, fills and a soft bloom on the beat.</summary>
internal static class PendoloGears
{
    public static void Gear(SKCanvas canvas, SKPath path, float cx, float cy, float rotation, float scale, SKColor stroke,
        float width, float alpha, SKColor fill, float fillAlpha, SKColor glow, float glowAlpha)
    {
        if (alpha <= 0.004f) return;
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(rotation);
        if (MathF.Abs(scale - 1f) > 0.0005f) canvas.Scale(scale, scale);
        if (fillAlpha > 0.004f)
        {
            using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = PendoloDraw.Alpha(fill, fillAlpha) };
            canvas.DrawPath(path, fillPaint);
        }

        if (glowAlpha > 0.012f)
        {
            using var bloom = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = width * 1.7f,
                StrokeJoin = SKStrokeJoin.Round,
                Color = PendoloDraw.Alpha(glow, glowAlpha),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.6f, width * 2.8f))
            };
            canvas.DrawPath(path, bloom);
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeJoin = SKStrokeJoin.Round,
            Color = PendoloDraw.Alpha(stroke, alpha)
        };
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    public static void Hairspring(SKCanvas canvas, SKPath path, float cx, float cy, float rotation, SKColor stroke, float width,
        float alpha, SKColor glow, float glowAlpha)
    {
        if (alpha <= 0.004f) return;
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(rotation);
        if (glowAlpha > 0.012f)
        {
            using var bloom = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = width * 2.2f,
                Color = PendoloDraw.Alpha(glow, glowAlpha),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.4f, width * 3.2f))
            };
            canvas.DrawPath(path, bloom);
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round,
            Color = PendoloDraw.Alpha(stroke, alpha)
        };
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    /// <summary>Spoked wheel: hub ring, rim ring, radial spokes and circular weight-reduction cut-outs.</summary>
    public static void Spoked(SKCanvas canvas, float cx, float cy, float hubR, float rimR, int spokes, float rotation,
        SKColor stroke, float width, float alpha, SKColor holeStroke, float holeAlpha, float fillAlpha, SKColor fill)
    {
        if (alpha <= 0.004f) return;
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(rotation);
        if (fillAlpha > 0.004f)
        {
            using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = PendoloDraw.Alpha(fill, fillAlpha) };
            canvas.DrawCircle(0, 0, rimR, fillPaint);
            canvas.DrawCircle(0, 0, hubR, fillPaint);
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            Color = PendoloDraw.Alpha(stroke, alpha)
        };
        canvas.DrawCircle(0, 0, hubR, paint);
        canvas.DrawCircle(0, 0, rimR, paint);
        var step = FoliaMath.Tau / spokes;
        for (var i = 0; i < spokes; i++)
        {
            var a = i * step;
            canvas.DrawLine(hubR * MathF.Cos(a), hubR * MathF.Sin(a), rimR * MathF.Cos(a), rimR * MathF.Sin(a), paint);
        }

        var midR = (hubR + rimR) * 0.5f;
        var holeR = (rimR - hubR) * 0.22f;
        if (holeAlpha > 0.004f && holeR > 1f)
        {
            paint.Color = PendoloDraw.Alpha(holeStroke, holeAlpha);
            paint.StrokeWidth = MathF.Max(0.6f, width * 0.86f);
            for (var i = 0; i < spokes; i++)
            {
                var a = i * step + step * 0.5f;
                canvas.DrawCircle(midR * MathF.Cos(a), midR * MathF.Sin(a), holeR, paint);
            }
        }

        canvas.Restore();
    }

    /// <summary>Double-ring bearing jewel; the flare is added by the overlay pass.</summary>
    public static void Jewel(SKCanvas canvas, float x, float y, float outerR, float innerR, SKColor stroke, SKColor fill,
        float strokeAlpha, float fillAlpha, float outerAlpha = 1f)
    {
        using var outer = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(0.7f, outerR * 0.42f),
            Color = PendoloDraw.Alpha(stroke, strokeAlpha * outerAlpha)
        };
        using var inner = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(0.5f, innerR * 0.42f), Color = PendoloDraw.Alpha(fill, fillAlpha * outerAlpha) };
        using var core = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(fill, fillAlpha * 0.9f * outerAlpha) };
        canvas.DrawCircle(x, y, outerR, outer);
        canvas.DrawCircle(x, y, innerR, inner);
        canvas.DrawCircle(x, y, innerR * 0.45f, core);
    }

    /// <summary>Guilloche engraving: alternating length radial rays inside the main wheel.</summary>
    public static void Guilloche(SKCanvas canvas, float cx, float cy, float innerR, float outerR, int count, float rotation,
        SKColor even, float evenAlpha, SKColor odd, float oddAlpha)
    {
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(rotation);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.75f };
        var shortInner = innerR + (outerR - innerR) * 0.34f;
        for (var i = 0; i < count; i++)
        {
            var a = i * FoliaMath.Tau / count;
            var evenRay = i % 2 == 0;
            var r0 = evenRay ? innerR : shortInner;
            paint.Color = PendoloDraw.Alpha(evenRay ? even : odd, evenRay ? evenAlpha : oddAlpha);
            canvas.DrawLine(r0 * MathF.Cos(a), r0 * MathF.Sin(a), outerR * MathF.Cos(a), outerR * MathF.Sin(a), paint);
        }

        canvas.Restore();
    }

    /// <summary>Geneva stripes on a transmission gear face, clipped to the gear's inner circle.</summary>
    public static void Geneva(SKCanvas canvas, float cx, float cy, float radius, float rotation, SKColor color, float alpha)
    {
        if (alpha <= 0.004f) return;
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(rotation);
        using var clip = new SKPath();
        clip.AddCircle(0, 0, radius);
        canvas.ClipPath(clip, antialias: true);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, Color = PendoloDraw.Alpha(color, alpha) };
        var span = radius * 1.9f;
        const int lines = 11;
        for (var i = 1; i < lines; i++)
        {
            var y = -span * 0.5f + span * i / lines;
            canvas.DrawLine(-radius, y, radius, y, paint);
        }

        canvas.Restore();
    }

    /// <summary>A tiny rivet ring along the main wheel rim.</summary>
    public static void Rivets(SKCanvas canvas, float cx, float cy, float radius, int count, float rotation, SKColor color, float alpha,
        float dotRadius)
    {
        if (alpha <= 0.004f) return;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(0.65f, dotRadius * 0.42f),
            Color = PendoloDraw.Alpha(color, alpha)
        };
        for (var i = 0; i < count; i++)
        {
            var a = i * FoliaMath.Tau / count + rotation;
            canvas.DrawCircle(cx + radius * MathF.Cos(a), cy + radius * MathF.Sin(a), dotRadius, paint);
        }
    }

    /// <summary>A small hand: a tapered pointer with a counterweight tail and a collar ring.</summary>
    public static void Hand(SKCanvas canvas, float cx, float cy, float angle, float length, float tail, float width, SKColor color,
        float alpha, SKColor glow, float glowAlpha)
    {
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateRadians(angle);
        var tip = length;
        var shoulder = length * 0.72f;
        using var path = new SKPath();
        path.MoveTo(-tail, 0);
        path.LineTo(-tail * 0.4f, -width * 0.42f);
        path.LineTo(0, -width * 0.62f);
        path.LineTo(shoulder, -width * 0.40f);
        path.LineTo(tip, 0);
        path.LineTo(shoulder, width * 0.40f);
        path.LineTo(0, width * 0.62f);
        path.LineTo(-tail * 0.4f, width * 0.42f);
        path.Close();
        if (glowAlpha > 0.012f)
        {
            using var bloom = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Fill, Color = PendoloDraw.Alpha(glow, glowAlpha),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.4f, width * 1.6f))
            };
            canvas.DrawPath(path, bloom);
        }

        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = PendoloDraw.Alpha(color, alpha) };
        canvas.DrawPath(path, fill);
        canvas.Restore();
    }
}
