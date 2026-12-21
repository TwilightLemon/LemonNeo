using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>Small reusable Skia primitives shared by the scenes.</summary>
internal static class FoliaDraw
{
    public static void Radial(SKCanvas canvas, float cx, float cy, float radius, SKColor color, float alpha,
        float squashY = 1f)
    {
        if (alpha <= .001f || radius <= 0) return;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), radius,
            [
                FoliaMath.WithAlpha(color, alpha), FoliaMath.WithAlpha(color, alpha * .46f),
                FoliaMath.WithAlpha(color, 0)
            ], [0, .45f, 1], SKShaderTileMode.Clamp);
        canvas.Save();
        canvas.Translate(cx, cy);
        if (MathF.Abs(squashY - 1) > .001f) canvas.Scale(1, squashY);
        canvas.DrawCircle(0, 0, radius, paint);
        canvas.Restore();
    }

    public static void Line(SKCanvas canvas, float x0, float y0, float x1, float y1, SKColor color, float width,
        float alpha = 1f)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.1f, width),
            StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(color, alpha)
        };
        canvas.DrawLine(x0, y0, x1, y1, paint);
    }

    public static void GlowLine(SKCanvas canvas, float x0, float y0, float x1, float y1, SKColor color, float width,
        float alpha)
    {
        if (alpha <= .001f) return;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(color, alpha * .6f),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, width * 2.4f)
        };
        canvas.DrawLine(x0, y0, x1, y1, paint);
    }

    public static void SoftDot(SKCanvas canvas, float x, float y, float radius, SKColor color, float alpha)
    {
        if (alpha <= .001f) return;
        using var halo = new SKPaint
        {
            IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha * .28f),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.5f, radius * 2.2f))
        };
        canvas.DrawCircle(x, y, radius * 1.8f, halo);
        using var core = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha) };
        canvas.DrawCircle(x, y, radius, core);
    }

    public static SKPath StarPath(float outer, float inner, int points = 4)
    {
        var path = new SKPath();
        Toggle(ref path);
        return path;
        void Toggle(ref SKPath p)
        {
            for (var i = 0; i < points * 2; i++)
            {
                var radius = i % 2 == 0 ? outer : inner;
                var angle = i * MathF.PI / points - MathF.PI / 2;
                var point = new SKPoint(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                if (i == 0) p.MoveTo(point);
                else p.LineTo(point);
            }

            p.Close();
        }
    }
}
