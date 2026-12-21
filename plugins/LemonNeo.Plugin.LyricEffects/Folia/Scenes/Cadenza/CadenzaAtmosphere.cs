using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Cadenza;

/// <summary>
/// Cadenza's experimental print-like world: cool ink blobs, a fine halftone dot field, paper grain, giant low-alpha
/// echoes of the line's own fragments, drifting translucent geometry (triangles, crosses, rings, diamonds) and the
/// shared Folia veil / dust. Everything derives from the frame palette so light and dark themes both hold up.
/// </summary>
internal sealed class CadenzaAtmosphere
{
    private readonly float _w;
    private readonly float _h;
    private readonly float _min;
    private readonly bool _light;
    private readonly SKColor _cool;
    private readonly SKColor _cool2;
    private readonly SKColor _violet;
    private readonly SKColor _warm;
    private readonly Shape[] _shapes;
    private readonly Dot[] _dots;
    private readonly Speck[] _specks;
    private readonly float _spacing;

    private readonly record struct Shape(int Kind, float X, float Y, float Size, float Rotate, int Tint, float FillMul,
        float StrokeMul, float Phase, float Speed, float Drift);

    private readonly record struct Dot(float X, float Y, float Weight, float Phase, int Tint);

    private readonly record struct Speck(float X, float Y, float Radius, float Alpha, float Phase, int Tint);

    public CadenzaAtmosphere(in FoliaFrame frame)
    {
        _w = frame.W;
        _h = frame.H;
        _min = frame.MinSide;
        _light = frame.Light;
        var palette = frame.Palette;
        // Derive a cool blue/indigo triad from the theme accent; gold stays the lyric's warm counterpoint.
        _cool = FoliaMath.ShiftHue(palette.Accent, 168f, _light ? .42f : .56f, _light ? .43f : .69f);
        _cool2 = FoliaMath.ShiftHue(palette.Accent, 208f, _light ? .38f : .50f, _light ? .40f : .63f);
        _violet = FoliaMath.ShiftHue(palette.Accent, 262f, _light ? .30f : .40f, _light ? .46f : .68f);
        _warm = FoliaMath.Mix(palette.Gold, palette.Warm, .42f);
        _shapes = BuildShapes();
        _spacing = MathF.Max(13f, _min * .034f);
        _dots = BuildDots(frame.Seed);
        _specks = BuildSpecks(frame.Seed);
    }

    private SKColor Tint(int index) => index switch
    {
        0 => _cool,
        1 => _cool2,
        2 => _warm,
        3 => _violet,
        _ => _cool
    };

    private Shape[] BuildShapes()
    {
        var s = _min;
        var w = _w;
        var h = _h;
        var seed = 37;
        float Jitter(int salt, float amount) => FoliaMath.Signed(seed + salt * 17, 7) * amount;
        return
        [
            new Shape(1, w * .846f, h * .195f, s * .112f, -12f + Jitter(1, 4f), 0, 1.0f, 1.12f, .4f, .17f, .10f),
            new Shape(0, w * .083f, h * .435f, s * .074f, 14f + Jitter(2, 5f), 1, .92f, 1.0f, 1.7f, .14f, .12f),
            new Shape(1, w * .895f, h * .565f, s * .084f, 18f + Jitter(3, 5f), 0, .68f, 1.0f, 2.9f, .20f, .09f),
            new Shape(3, w * .552f, h * .135f, s * .094f, -20f + Jitter(4, 5f), 0, .10f, 1.05f, 3.6f, .12f, .07f),
            new Shape(1, w * .142f, h * .655f, s * .074f, 24f + Jitter(5, 5f), 0, .58f, 1.0f, 4.8f, .18f, .10f),
            new Shape(0, w * .435f, h * .885f, s * .060f, 11f + Jitter(6, 4f), 0, .62f, 1.0f, 5.5f, .16f, .07f),
            new Shape(3, w * .706f, h * .682f, s * .072f, 26f + Jitter(7, 6f), 1, .07f, .95f, .9f, .15f, .11f),
            new Shape(2, w * .083f, h * .885f, s * .080f, 0f, 1, 0f, 1.0f, 2.2f, .13f, .05f),
            new Shape(1, w * .214f, h * .148f, s * .048f, -26f + Jitter(8, 5f), 3, .62f, 1.0f, 3.1f, .21f, .10f),
            new Shape(2, w * .786f, h * .852f, s * .100f, 20f + Jitter(9, 6f), 3, 0f, .82f, 5.9f, .11f, .06f)
        ];
    }

    private Dot[] BuildDots(int seed)
    {
        var list = new List<Dot>(700);
        var spacing = _spacing;
        var w = _w;
        var h = _h;
        var rows = (int)MathF.Ceiling(h / spacing);
        var cols = (int)MathF.Ceiling(w / spacing);
        var hashBase = seed * 13 + 503;
        for (var ry = 0; ry < rows; ry++)
        for (var cx = 0; cx < cols; cx++)
        {
            var i = ry * cols + cx;
            var x = (cx + .5f) * spacing + (ry % 2 == 0 ? 0f : spacing * .5f);
            var y = (ry + .5f) * spacing;
            var dx = (x - w * .5f) / (w * .5f);
            var dy = (y - h * .5f) / (h * .5f);
            var radius = MathF.Sqrt(dx * dx + dy * dy) / 1.4142f;
            var weight = FoliaMath.Smooth(FoliaMath.Clamp01((radius - .44f) / .44f));
            if (weight < .10f) continue;
            var r = FoliaMath.Hash(hashBase + i * 53, 3);
            var tint = r < .10f ? 2 : r < .38f ? 1 : 0;
            list.Add(new Dot(x, y, weight, FoliaMath.Hash(hashBase + i * 53, 5) * FoliaMath.Tau, tint));
        }

        return [.. list];
    }

    private Speck[] BuildSpecks(int seed)
    {
        const int count = 150;
        var list = new Speck[count];
        for (var i = 0; i < count; i++)
        {
            var x = FoliaMath.Hash(seed * 7 + i * 97, 1) * _w;
            var y = FoliaMath.Hash(seed * 7 + i * 97, 2) * _h;
            var size = .55f + FoliaMath.Hash(seed * 7 + i * 97, 3) * 1.25f;
            var alpha = .045f + FoliaMath.Hash(seed * 7 + i * 97, 4) * .11f;
            var tint = i % 9 == 0 ? 1 : i % 7 == 0 ? 2 : 0;
            list[i] = new Speck(x, y, size * _min / 720f, alpha * (_light ? .8f : 1f),
                FoliaMath.Hash(seed * 7 + i * 97, 6) * FoliaMath.Tau, tint);
        }

        return list;
    }

    // ------------------------------------------------------------------ background layers

    public void PaintBase(SKCanvas canvas, in FoliaFrame frame, CadenzaLayout layout)
    {
        var reduce = frame.ReduceMotion;
        var exit = reduce ? 0f : frame.Exit;
        FoliaDecor.Paint(canvas, frame, .9f, variant: 5, veil: .34f, dust: true, shapes: false);
        PaintBlobs(canvas, frame);
        PaintHalftone(canvas, frame);
        PaintSpecks(canvas, frame, exit);
        PaintEchoes(canvas, frame, layout);
        PaintShapes(canvas, frame, exit);
    }

    private void PaintBlobs(SKCanvas canvas, in FoliaFrame frame)
    {
        var reduce = frame.ReduceMotion;
        var t = reduce ? 0f : (float)frame.Time;
        var audio = frame.Audio;
        var pulse = audio.HasSignal ? audio.Bass * .6f + audio.Beat * .35f : audio.WordPulse * .5f;
        pulse = FoliaMath.Clamp01(pulse);
        var palette = frame.Palette;
        Blob(canvas, _w * (.20f + .024f * MathF.Sin(t * .08f)), _h * (.345f + .020f * MathF.Cos(t * .11f)),
            _w * .36f, _h * .35f, _cool, (_light ? .065f : .135f) * (.85f + pulse * .55f), -16f);
        Blob(canvas, _w * (.80f + .020f * MathF.Cos(t * .09f)), _h * (.64f + .022f * MathF.Sin(t * .12f)),
            _w * .31f, _h * .33f, _cool2, (_light ? .05f : .115f) * (.85f + pulse * .55f), 22f);
        Blob(canvas, _w * .50f, _h * .46f, _w * .28f, _h * .27f, palette.Accent,
            (_light ? .03f : .065f) * (.8f + pulse * .8f), 0f);
        Blob(canvas, _w * .925f, _h * .08f, _w * .16f, _h * .20f, _violet, (_light ? .035f : .07f) * (.8f + pulse * .4f), 30f);
    }

    private static void Blob(SKCanvas canvas, float cx, float cy, float rx, float ry, SKColor color, float alpha, float rotDeg)
    {
        if (alpha <= .002f || rx <= 1f || ry <= 1f) return;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), 1f,
            [FoliaMath.WithAlpha(color, alpha), FoliaMath.WithAlpha(color, alpha * .52f), FoliaMath.WithAlpha(color, 0)],
            [0f, .46f, 1f], SKShaderTileMode.Clamp);
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(rotDeg);
        canvas.Scale(rx, ry);
        canvas.DrawCircle(0, 0, 1f, paint);
        canvas.Restore();
    }

    private void PaintHalftone(SKCanvas canvas, in FoliaFrame frame)
    {
        var reduce = frame.ReduceMotion;
        var t = reduce ? 0f : (float)frame.Time;
        var exit = reduce ? 0f : frame.Exit;
        var audio = frame.Audio;
        var bass = audio.HasSignal ? audio.Bass : audio.WordPulse * .55f;
        var beat = audio.HasSignal ? audio.Beat : audio.WordPulse * .5f;
        var fade = 1f - exit * .35f;
        var baseAlpha = _light ? .17f : .185f;
        using var paint = new SKPaint { IsAntialias = true };
        foreach (var dot in _dots)
        {
            var wave = .5f + .5f * MathF.Sin(dot.X * .031f + dot.Y * .027f + dot.Phase + t * 1.15f);
            var radius = _spacing * (.036f + .058f * wave) * (.72f + .36f * bass + .22f * beat);
            if (radius < .2f) continue;
            var alpha = dot.Weight * baseAlpha * (.34f + .68f * wave) * (.85f + .32f * bass) * fade;
            if (alpha < .006f) continue;
            paint.Color = FoliaMath.WithAlpha(Tint(dot.Tint), alpha);
            canvas.DrawCircle(dot.X, dot.Y, radius, paint);
        }
    }

    private void PaintSpecks(SKCanvas canvas, in FoliaFrame frame, float exit)
    {
        var reduce = frame.ReduceMotion;
        var t = reduce ? 0f : (float)frame.Time;
        var audio = frame.Audio;
        var bass = audio.HasSignal ? audio.Bass : audio.WordPulse * .5f;
        using var paint = new SKPaint { IsAntialias = true };
        var fade = 1f - exit * .3f;
        foreach (var speck in _specks)
        {
            var twinkle = reduce ? .82f : .72f + .28f * MathF.Sin(t * .9f + speck.Phase);
            var color = speck.Tint == 0 ? frame.Palette.Ink : speck.Tint == 1 ? _cool : _warm;
            paint.Color = FoliaMath.WithAlpha(color, speck.Alpha * twinkle * (.82f + bass * .35f) * fade);
            canvas.DrawCircle(speck.X, speck.Y, speck.Radius, paint);
        }
    }

    private void PaintEchoes(SKCanvas canvas, in FoliaFrame frame, CadenzaLayout layout)
    {
        if (layout.Echoes.Length == 0) return;
        var reduce = frame.ReduceMotion;
        var t = reduce ? 0f : (float)frame.Time;
        var exit = reduce ? 0f : frame.Exit;
        var audio = frame.Audio;
        var bass = audio.HasSignal ? audio.Bass : audio.WordPulse * .5f;
        var enter = reduce ? 1f : FoliaMath.Lerp(.20f, 1f, FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs + 240d) / 620f)));
        var glyphs = layout.Line.Glyphs;
        var baseline = layout.Font.BaselineAt(0f);
        foreach (var echo in layout.Echoes)
        {
            var unit = layout.Units[echo.UnitIndex];
            var x = echo.X + MathF.Sin(t * .11f + echo.Phase) * echo.DriftX;
            var y = echo.Y + MathF.Cos(t * .13f + echo.Phase * 1.27f) * echo.DriftY;
            var rot = echo.Rotate + MathF.Sin(t * .09f + echo.Phase * .7f) * 3.4f;
            var scale = echo.Scale * (1f + .03f * MathF.Sin(t * .17f + echo.Phase) + bass * .05f);
            var fade = enter * (1f - exit * .55f) * (.94f + bass * .25f);
            if (fade <= .01f) continue;
            var tint = Tint(echo.Tint);
            var origin = glyphs[unit.FirstGlyph].X;
            var mid = origin + unit.BaseWidth * .5f;
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(rot);
            canvas.Scale(scale, scale);
            if (echo.FillAlpha > .001f)
            {
                using var fill = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, echo.FillAlpha * fade)
                };
                for (var i = unit.FirstGlyph; i < unit.LastGlyph; i++)
                {
                    var glyph = glyphs[i];
                    if (glyph.IsSpace) continue;
                    canvas.DrawText(glyph.Text, glyph.X - mid, baseline, glyph.Font, fill);
                }
            }

            if (echo.StrokeAlpha > .001f)
            {
                using var stroke = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.7f, 1.15f / scale),
                    Color = FoliaMath.WithAlpha(tint, echo.StrokeAlpha * fade)
                };
                for (var i = unit.FirstGlyph; i < unit.LastGlyph; i++)
                {
                    var glyph = glyphs[i];
                    if (glyph.IsSpace) continue;
                    canvas.DrawText(glyph.Text, glyph.X - mid, baseline, glyph.Font, stroke);
                }
            }

            canvas.Restore();
        }
    }

    private void PaintShapes(SKCanvas canvas, in FoliaFrame frame, float exit)
    {
        var reduce = frame.ReduceMotion;
        var t = reduce ? 0f : (float)frame.Time;
        var audio = frame.Audio;
        var bass = audio.HasSignal ? audio.Bass : audio.WordPulse * .55f;
        var beat = audio.HasSignal ? audio.Beat : audio.WordPulse * .5f;
        var fade = 1f - exit * .4f;
        var fillBase = (_light ? .095f : .145f) * (.82f + bass * .45f + beat * .18f);
        var strokeBase = _light ? .24f : .31f;
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1f, _min * .0015f) };
        using var ringStroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1.1f, _min * .0018f) };
        foreach (var shape in _shapes)
        {
            var tint = Tint(shape.Tint);
            var drift = reduce ? 0f : shape.Drift;
            var x = shape.X + MathF.Sin(t * shape.Speed + shape.Phase) * shape.Size * drift;
            var y = shape.Y + MathF.Cos(t * shape.Speed * .83f + shape.Phase * 1.3f) * shape.Size * drift * .8f;
            var rot = shape.Rotate + MathF.Sin(t * shape.Speed * .7f + shape.Phase) * 5f;
            var scale = 1f + (reduce ? 0f : .035f * MathF.Sin(t * shape.Speed * 1.1f + shape.Phase)) + bass * .07f + beat * .035f;
            var size = shape.Size;
            fill.Color = FoliaMath.WithAlpha(tint, fillBase * shape.FillMul * fade);
            stroke.Color = FoliaMath.WithAlpha(tint, strokeBase * shape.StrokeMul * fade);
            ringStroke.Color = FoliaMath.WithAlpha(tint, strokeBase * shape.StrokeMul * .8f * fade);
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(rot);
            canvas.Scale(scale, scale);
            switch (shape.Kind)
            {
                case 0:
                    DrawCross(canvas, size, fill, stroke);
                    break;
                case 1:
                    DrawTriangle(canvas, size, fill, stroke);
                    break;
                case 2:
                    canvas.DrawCircle(0, 0, size * .82f, ringStroke);
                    canvas.DrawCircle(0, 0, size * .60f, ringStroke);
                    break;
                default:
                    DrawDiamond(canvas, size, fill, stroke);
                    break;
            }

            canvas.Restore();
        }
    }

    private static void DrawCross(SKCanvas canvas, float size, SKPaint fill, SKPaint stroke)
    {
        var arm = size * .32f;
        using var path = new SKPath();
        path.AddRect(new SKRect(-arm, -size, arm, size));
        path.AddRect(new SKRect(-size, -arm, size, arm));
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);
    }

    private static void DrawTriangle(SKCanvas canvas, float size, SKPaint fill, SKPaint stroke)
    {
        using var path = new SKPath();
        path.MoveTo(-size * .86f, size * .70f);
        path.LineTo(size * .92f, size * .22f);
        path.LineTo(-size * .18f, -size * .82f);
        path.Close();
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);
    }

    private static void DrawDiamond(SKCanvas canvas, float size, SKPaint fill, SKPaint stroke)
    {
        using var path = new SKPath();
        path.MoveTo(-size * .86f, -size * .18f);
        path.LineTo(-size * .08f, -size * .88f);
        path.LineTo(size * .88f, -size * .02f);
        path.LineTo(size * .06f, size * .86f);
        path.Close();
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);
    }

    /// <summary>Small registration marks in the four corners, an editorial / experimental-print touch.</summary>
    public void PaintTicks(SKCanvas canvas, in FoliaFrame frame)
    {
        var reduce = frame.ReduceMotion;
        var exit = reduce ? 0f : frame.Exit;
        var alpha = (_light ? .26f : .24f) * (1f - exit * .5f);
        var arm = MathF.Max(3.5f, _min * .0075f);
        var color = _cool;
        var width = MathF.Max(1f, _min * .0014f);
        float[] xs = [_w * .042f, _w * .958f];
        float[] ys = [_h * .075f, _h * .925f];
        foreach (var x in xs)
        foreach (var y in ys)
        {
            FoliaDraw.Line(canvas, x - arm, y, x + arm, y, color, width, alpha);
            FoliaDraw.Line(canvas, x, y - arm, x, y + arm, color, width, alpha);
        }

        var dotAlpha = alpha * 1.4f;
        FoliaDraw.SoftDot(canvas, _w * .5f, _h * .922f, MathF.Max(1.3f, _min * .0024f), _warm, dotAlpha);
    }
}
