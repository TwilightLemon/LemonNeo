using Avalonia;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

/// <summary>
/// Lumiere's procedural "graphic groups": geometric optical diagrams scattered around the lyric, a constellation
/// cluster that draws itself in at line start, twinkling stars, and the viewfinder frame overlay. Purely
/// deterministic from the document seed and line index, so every frame is a closed function of time.
/// </summary>
internal sealed class LumiereLineArt
{
    private const float Tau = MathF.PI * 2f;

    private readonly float _w, _h, _min;
    private readonly bool _light;
    private readonly int _seed;
    private readonly Figure[] _figures;
    private readonly Constellation _cluster;
    private readonly Star[] _stars;
    private readonly float _haloCx, _haloCy, _haloRx, _haloRy, _haloTilt, _haloPhase;

    private enum Kind { Disc, Triangle, Sun, Leaf, Orbits, DashedSquare, TiltedSquares, RingPair, ArcMeter }

    private struct Figure
    {
        public Kind Kind;
        public float X, Y, Size, Rotation, Alpha, Phase, Spin, Delay;
        public int Tint;
    }

    private struct Star
    {
        public float X, Y, Size, Phase, Speed, Bright;
    }

    private sealed class Constellation
    {
        public required float[] X;
        public required float[] Y;
        public required float[] Phase;
        public required float[] Bright;
        public required int[] EdgeA;
        public required int[] EdgeB;
        public required float Delay;
        public required float Reveal;
    }

    public LumiereLineArt(in FoliaFrame frame, Rect keepOut)
    {
        _w = frame.W;
        _h = frame.H;
        _min = MathF.Min(_w, _h);
        _light = frame.Light;
        _seed = unchecked((int)((uint)frame.Seed * 2654435761u) ^ (frame.Index * 40503 + 97));
        _figures = BuildFigures(keepOut);
        _cluster = BuildCluster(keepOut);
        _stars = BuildStars(keepOut);
        _haloCx = _w * .5f;
        _haloCy = _h * .468f;
        _haloRx = _w * .435f;
        _haloRy = _h * .315f;
        _haloTilt = (R(91) - .5f) * .10f;
        _haloPhase = R(92);
    }

    private float R(int i) => FoliaMath.Hash(_seed + i * 131, 29);

    private float S(int i) => R(i) * 2f - 1f;

    private void ClampInside(ref float x, ref float y, float margin)
    {
        x = Math.Clamp(x, margin, _w - margin);
        y = Math.Clamp(y, margin, _h - margin);
    }

    /// <summary>Keep a figure's bounding circle outside the lyric block unless it intentionally sits behind it.</summary>
    private (float X, float Y) Place(float nx, float ny, float radius, Rect keepOut, bool avoidText = true)
    {
        var x = nx * _w;
        var y = ny * _h;
        ClampInside(ref x, ref y, radius + 6f);
        if (avoidText && CircleOverlaps(x, y, radius + 6f, keepOut))
        {
            var above = (float)keepOut.Y - radius - 12f;
            var below = (float)keepOut.Bottom + radius + 12f;
            if (above >= radius + 8f && (y - above <= below - y || below > _h - radius - 8f)) y = above;
            else if (below <= _h - radius - 8f) y = below;
            else
            {
                x = (float)keepOut.X - radius - 14f;
                if (x < radius + 8f) x = (float)keepOut.Right + radius + 14f;
                ClampInside(ref x, ref y, radius + 6f);
            }
        }

        return (x, y);
    }

    private static bool CircleOverlaps(float x, float y, float r, Rect rect) =>
        x + r > rect.X && x - r < rect.Right && y + r > rect.Y && y - r < rect.Bottom;

    private Figure[] BuildFigures(Rect keepOut)
    {
        var list = new List<Figure>(10);
        // Big filled disc, top-left.
        var discSize = _min * (.068f + .024f * R(1));
        var disc = Place(.15f + .08f * R(2), .155f + .06f * R(3), discSize * 1.05f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.Disc, X = disc.X, Y = disc.Y, Size = discSize, Rotation = R(4) * Tau, Alpha = 1f,
            Phase = R(5) * Tau, Spin = .03f + .05f * R(6), Tint = 0, Delay = .04f
        });

        // Little sun / sparkle icon in the upper band.
        var sunSize = _min * (.030f + .012f * R(7));
        var sun = Place(.34f + .07f * R(8), .105f + .045f * R(9), sunSize * 1.2f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.Sun, X = sun.X, Y = sun.Y, Size = sunSize, Rotation = R(10) * .6f, Alpha = 1f,
            Phase = R(11) * Tau, Spin = .08f + .06f * R(12), Tint = 0, Delay = .12f
        });

        // Protractor arc hanging from the top edge like a stage truss gauge.
        var arcSize = _min * (.105f + .035f * R(13));
        list.Add(new Figure
        {
            Kind = Kind.ArcMeter, X = _w * (.5f + .05f * S(14)), Y = _h * .012f, Size = arcSize,
            Rotation = -.10f + .20f * S(15), Alpha = 1f, Phase = R(16) * Tau, Spin = .012f, Tint = 1, Delay = .2f
        });

        // Translucent triangle peeking from behind the lyric (the preview's blue shard).
        list.Add(new Figure
        {
            Kind = Kind.Triangle, X = _w * (.135f + .045f * R(17)), Y = _h * (.405f + .09f * S(18)),
            Size = _min * (.082f + .032f * R(19)), Rotation = -.55f + 1.1f * R(20), Alpha = 1f,
            Phase = R(21) * Tau, Spin = .018f + .014f * R(22), Tint = 0, Delay = .1f
        });

        // Ring pair, right side.
        var ringSize = _min * (.058f + .022f * R(23));
        var ring = Place(.895f + .03f * S(24), .325f + .04f * R(25), ringSize * 1.25f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.RingPair, X = ring.X, Y = ring.Y, Size = ringSize, Rotation = R(26) * Tau, Alpha = 1f,
            Phase = R(27) * Tau, Spin = .05f + .05f * R(28), Tint = 0, Delay = .16f
        });

        // Astral orbit set, right-lower.
        var orbitSize = _min * (.070f + .026f * R(29));
        var orbit = Place(.82f + .05f * S(30), .635f + .035f * R(31), orbitSize * 1.12f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.Orbits, X = orbit.X, Y = orbit.Y, Size = orbitSize, Rotation = -.35f + .7f * R(32),
            Alpha = 1f, Phase = R(33) * Tau, Spin = .02f, Tint = 0, Delay = .24f
        });

        // Leaf outline, bottom-left.
        var leafSize = _min * (.048f + .020f * R(34));
        var leaf = Place(.105f + .035f * R(35), .795f + .03f * R(36), leafSize * 1.1f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.Leaf, X = leaf.X, Y = leaf.Y, Size = leafSize, Rotation = .5f + .7f * S(37), Alpha = 1f,
            Phase = R(38) * Tau, Spin = .02f + .02f * R(39), Tint = 0, Delay = .2f
        });

        // Tilted filled squares, bottom-left.
        var squareSize = _min * (.032f + .013f * R(40));
        var squares = Place(.195f + .05f * R(41), .855f + .02f * R(42), squareSize * 1.5f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.TiltedSquares, X = squares.X, Y = squares.Y, Size = squareSize, Rotation = .2f + .5f * S(43),
            Alpha = 1f, Phase = R(44) * Tau, Spin = .04f, Tint = 0, Delay = .28f
        });

        // Dashed pocket square, right-lower.
        var dashSize = _min * (.024f + .011f * R(45));
        var dash = Place(.935f + .02f * S(46), .755f + .04f * R(47), dashSize * 1.3f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.DashedSquare, X = dash.X, Y = dash.Y, Size = dashSize, Rotation = .25f + .55f * R(48),
            Alpha = 1f, Phase = R(49) * Tau, Spin = .06f + .05f * R(50), Tint = 1, Delay = .3f
        });

        // Tiny open ring on the left edge, a quiet counterweight to the right-hand orbits.
        var smallRing = _min * (.022f + .010f * R(51));
        var small = Place(.062f + .018f * R(52), .62f + .05f * R(53), smallRing * 1.3f, keepOut);
        list.Add(new Figure
        {
            Kind = Kind.RingPair, X = small.X, Y = small.Y, Size = smallRing * .62f, Rotation = R(54) * Tau,
            Alpha = .8f, Phase = R(55) * Tau, Spin = .07f, Tint = 1, Delay = .34f
        });

        return list.ToArray();
    }

    private Constellation BuildCluster(Rect keepOut)
    {
        // Region in the upper-right band; shrink/shift if the stage is very tall or the lyric block is high.
        var x0 = _w * .615f;
        var x1 = _w * .955f;
        var y0 = _h * .075f;
        var y1 = _h * .285f;
        var top = (float)keepOut.Y;
        if (y1 > top - 18f) y1 = MathF.Max(y0 + _h * .085f, top - 18f);
        const int chain = 7;
        var count = chain + 1; // extra branch star
        var xs = new float[count];
        var ys = new float[count];
        var phases = new float[count];
        var bright = new float[count];
        var edgeA = new List<int>(chain + 2);
        var edgeB = new List<int>(chain + 2);
        for (var i = 0; i < chain; i++)
        {
            var fx = (i + .5f) / chain + (R(60 + i * 4) - .5f) * .14f;
            var fy = .16f + .68f * R(61 + i * 4) + .13f * MathF.Sin(i * 1.63f + R(62) * Tau);
            xs[i] = x0 + Math.Clamp(fx, 0f, 1f) * (x1 - x0);
            ys[i] = y0 + Math.Clamp(fy, 0f, 1f) * (y1 - y0);
            phases[i] = R(64 + i * 4) * Tau;
            bright[i] = i switch { 0 => .95f, 2 => .62f, 3 => .86f, 6 => .98f, _ => .42f + .2f * R(65 + i * 4) };
            if (i > 0)
            {
                edgeA.Add(i - 1);
                edgeB.Add(i);
            }
        }

        // A branch star hanging off the middle of the chain.
        var bx = Math.Clamp(.5f + .08f * S(70), 0f, 1f);
        xs[chain] = x0 + bx * (x1 - x0);
        ys[chain] = y0 + Math.Clamp(.06f + .34f * R(71), 0f, 1f) * (y1 - y0);
        phases[chain] = R(72) * Tau;
        bright[chain] = .80f;
        edgeA.Add(3);
        edgeB.Add(chain);
        // A faint chord to close a constellation "kite".
        if (R(73) > .25f)
        {
            edgeA.Add(1);
            edgeB.Add(3);
        }

        return new Constellation
        {
            X = xs, Y = ys, Phase = phases, Bright = bright, EdgeA = edgeA.ToArray(), EdgeB = edgeB.ToArray(),
            Delay = .08f + .16f * R(74), Reveal = .90f + .30f * R(75)
        };
    }

    private Star[] BuildStars(Rect keepOut)
    {
        var stars = new List<Star>(16);
        var count = 14;
        for (var i = 0; i < count; i++)
        {
            float x, y;
            var zone = R(100 + i * 3);
            if (zone < .36f)
            {
                x = _w * (.08f + .84f * R(101 + i * 3));
                y = _h * (.055f + .075f * R(102 + i * 3));
            }
            else if (zone < .68f)
            {
                x = _w * (.075f + .85f * R(101 + i * 3));
                y = _h * (.875f + .055f * R(102 + i * 3));
            }
            else
            {
                var left = R(101 + i * 3) < .5f;
                x = _w * (left ? .03f + .035f * R(102 + i * 3) : .935f + .035f * R(102 + i * 3));
                y = _h * (.16f + .68f * R(101 + i * 3));
            }

            if (CircleOverlaps(x, y, 9f, keepOut))
            {
                x = _w * (R(101 + i * 3) < .5f ? .035f : .965f);
                y = _h * (.12f + .7f * R(102 + i * 3));
            }

            ClampInside(ref x, ref y, 8f);
            stars.Add(new Star
            {
                X = x, Y = y, Size = 2.6f + 4.6f * R(103 + i * 3) * R(103 + i * 3),
                Phase = R(104 + i * 3) * Tau, Speed = .7f + 1.5f * R(105 + i * 3), Bright = .55f + .45f * R(106 + i * 3)
            });
        }

        return stars.ToArray();
    }

    public void Paint(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy, float treble)
    {
        var palette = frame.Palette;
        var tone = LumiereTone.Decor(palette, _light);
        var warm = LumiereTone.Lit(palette, _light);
        var accent = LumiereTone.RomanText(palette, _light);
        var fade = enter * (1f - .68f * exit);

        DrawHalo(canvas, tone, warm, time, fade, energy);

        var elapsed = (float)frame.ElapsedMs / 1000f;
        foreach (var figure in _figures)
        {
            var reveal = FoliaMath.Smooth(FoliaMath.Clamp01((elapsed + .28f - figure.Delay) / .85f));
            if (reveal <= .01f) continue;
            DrawFigure(canvas, in figure, tone, warm, accent, time, fade * reveal, energy);
        }

        DrawConstellation(canvas, _cluster, tone, warm, accent, time, elapsed, fade, energy, treble);

        foreach (var star in _stars)
        {
            var reveal = FoliaMath.Smooth(FoliaMath.Clamp01((elapsed + .35f) / .8f));
            if (reveal <= .01f) continue;
            var twinkle = .42f + .58f * FoliaMath.Sin01(time * star.Speed + star.Phase);
            twinkle = MathF.Min(1.35f, twinkle + treble * .28f + energy * .14f);
            var alpha = fade * reveal * star.Bright * (.28f + .72f * twinkle);
            if (alpha <= .015f) continue;
            var x = star.X + MathF.Sin(time * .19f + star.Phase) * 2.4f;
            var y = star.Y + MathF.Cos(time * .16f + star.Phase * 1.4f) * 2.0f;
            DrawSpark(canvas, x, y, star.Size * (.75f + .55f * twinkle), warm, alpha * .9f, time * .25f + star.Phase);
        }
    }

    private void DrawHalo(SKCanvas canvas, SKColor tone, SKColor warm, float time, float fade, float energy)
    {
        if (fade <= .01f) return;
        canvas.Save();
        canvas.Translate(_haloCx, _haloCy);
        canvas.RotateDegrees(_haloTilt * 180f / MathF.PI);
        const int segments = 84;
        var phase = time * .018f * (_haloPhase > .5f ? 1f : -1f);
        for (var i = 0; i < segments; i++)
        {
            if (i % 3 == 2) continue;
            var a0 = i * Tau / segments + phase + _haloPhase * Tau;
            var a1 = (i + .70f) * Tau / segments + phase + _haloPhase * Tau;
            FoliaDraw.Line(canvas, MathF.Cos(a0) * _haloRx, MathF.Sin(a0) * _haloRy,
                MathF.Cos(a1) * _haloRx, MathF.Sin(a1) * _haloRy, tone, .9f, fade * .17f);
        }

        // Two fixed alignment ticks on the ellipse and a slow satellite.
        ReadOnlySpan<float> ticks = [.18f, .68f];
        foreach (var tick in ticks)
        {
            var tx = MathF.Cos(tick * Tau) * _haloRx;
            var ty = MathF.Sin(tick * Tau) * _haloRy;
            FoliaDraw.Line(canvas, tx, ty - 4f, tx, ty + 4f, warm, 1f, fade * .36f);
        }

        var ang = time * .19f + _haloPhase * Tau;
        var px = MathF.Cos(ang) * _haloRx;
        var py = MathF.Sin(ang) * _haloRy;
        FoliaDraw.SoftDot(canvas, px, py, 2.5f + energy * 1.1f, warm, fade * (.68f + .25f * energy));
        canvas.Restore();
    }

    private void DrawFigure(SKCanvas canvas, in Figure f, SKColor tone, SKColor warm, SKColor accent, float time,
        float alpha, float energy)
    {
        var s = f.Size;
        var tint = f.Tint == 1 ? FoliaMath.Mix(tone, accent, .55f) : f.Tint == 2 ? warm : tone;
        var bobX = MathF.Sin(time * .27f + f.Phase) * s * .05f;
        var bobY = MathF.Cos(time * .21f + f.Phase * 1.4f) * s * .04f;
        canvas.Save();
        canvas.Translate(f.X + bobX, f.Y + bobY);
        canvas.RotateDegrees(f.Rotation * 180f / MathF.PI + time * f.Spin * 180f / MathF.PI);
        switch (f.Kind)
        {
            case Kind.Disc:
                DrawDisc(canvas, s, tint, warm, alpha, time, f.Phase);
                break;
            case Kind.Triangle:
                DrawTriangle(canvas, s, tint, warm, alpha);
                break;
            case Kind.Sun:
                DrawSun(canvas, s, tint, warm, alpha, time, f.Phase);
                break;
            case Kind.Leaf:
                DrawLeaf(canvas, s, tint, warm, alpha);
                break;
            case Kind.Orbits:
                DrawOrbits(canvas, s, tint, warm, alpha, time, f.Phase);
                break;
            case Kind.DashedSquare:
                DrawDashedSquare(canvas, s, tint, warm, alpha, time);
                break;
            case Kind.TiltedSquares:
                DrawTiltedSquares(canvas, s, tint, warm, alpha);
                break;
            case Kind.RingPair:
                DrawRingPair(canvas, s, tint, warm, alpha, time, f.Phase);
                break;
            default:
                DrawArcMeter(canvas, s, tint, warm, alpha);
                break;
        }

        canvas.Restore();
    }

    private void DrawDisc(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha, float time, float phase)
    {
        using (var fill = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Fill,
                   Color = FoliaMath.WithAlpha(tone, alpha * (_light ? .17f : .145f))
               })
        {
            canvas.DrawCircle(0, 0, s * .88f, fill);
        }

        using (var ring = Stroke(tone, alpha * .30f, 1.05f))
            canvas.DrawCircle(0, 0, s * .90f, ring);
        using (var inner = Stroke(tone, alpha * .12f, .9f))
            canvas.DrawCircle(0, 0, s * .56f, inner);
        var a = time * .20f + phase;
        FoliaDraw.SoftDot(canvas, MathF.Cos(a) * s * .90f, MathF.Sin(a) * s * .90f, MathF.Max(1.3f, s * .035f), warm,
            alpha * .82f);
    }

    private void DrawTriangle(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha)
    {
        using var path = new SKPath();
        path.MoveTo(s * .12f, -s * 1.04f);
        path.LineTo(-s * .94f, s * .68f);
        path.LineTo(s * 1.00f, s * .46f);
        path.Close();
        using (var fill = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Fill,
                   Color = FoliaMath.WithAlpha(FoliaMath.Darken(tone, .12f), alpha * (_light ? .17f : .14f))
               })
        {
            canvas.DrawPath(path, fill);
        }

        using (var stroke = Stroke(tone, alpha * .36f, 1.1f))
            canvas.DrawPath(path, stroke);
        FoliaDraw.SoftDot(canvas, s * .12f, -s * 1.04f, MathF.Max(1.3f, s * .045f), warm, alpha * .85f);
    }

    private void DrawSun(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha, float time, float phase)
    {
        using (var ring = Stroke(tone, alpha * .42f, 1.2f))
            canvas.DrawCircle(0, 0, s * .30f, ring);
        for (var k = 0; k < 8; k++)
        {
            var a = k * Tau / 8f + time * .10f + phase * .2f;
            var len = k % 2 == 0 ? .88f : .72f;
            len *= 1f + .04f * MathF.Sin(time * 1.15f + k * 1.3f);
            FoliaDraw.Line(canvas, MathF.Cos(a) * s * .50f, MathF.Sin(a) * s * .50f, MathF.Cos(a) * s * len,
                MathF.Sin(a) * s * len, tone, 1.15f, alpha * .50f);
        }

        FoliaDraw.SoftDot(canvas, 0, 0, MathF.Max(1.4f, s * .06f), warm, alpha * .9f);
    }

    private void DrawLeaf(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha)
    {
        using var path = new SKPath();
        path.MoveTo(0, s * .92f);
        path.CubicTo(s * .64f, s * .44f, s * .60f, -s * .46f, 0, -s * .98f);
        path.CubicTo(-s * .60f, -s * .46f, -s * .64f, s * .44f, 0, s * .92f);
        path.Close();
        using (var stroke = Stroke(tone, alpha * .36f, 1.15f))
            canvas.DrawPath(path, stroke);
        FoliaDraw.Line(canvas, 0, s * .92f, 0, -s * .70f, tone, .9f, alpha * .22f);
        FoliaDraw.Line(canvas, 0, s * .20f, s * .30f, s * -.08f, tone, .85f, alpha * .18f);
        FoliaDraw.Line(canvas, 0, s * .20f, -s * .30f, s * -.08f, tone, .85f, alpha * .18f);
        FoliaDraw.SoftDot(canvas, 0, -s * .98f, MathF.Max(1.2f, s * .045f), warm, alpha * .72f);
    }

    private void DrawOrbits(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha, float time, float phase)
    {
        ReadOnlySpan<float> tilts = [.0f, .92f, -.86f];
        for (var k = 0; k < tilts.Length; k++)
        {
            canvas.Save();
            canvas.RotateDegrees(tilts[k] * 180f / MathF.PI);
            using (var ellipse = Stroke(tone, alpha * (.32f - k * .065f), 1.1f - k * .12f))
                canvas.DrawOval(new SKRect(-s, -s * .36f, s, s * .36f), ellipse);
            canvas.Restore();
        }

        FoliaDraw.SoftDot(canvas, 0, 0, MathF.Max(1.4f, s * .055f), warm, alpha * .85f);
        // Planet travelling on the first orbit.
        var a = time * .52f + phase;
        var px = MathF.Cos(a) * s;
        var py = MathF.Sin(a) * s * .36f;
        FoliaDraw.Radial(canvas, px, py, s * .34f, warm, alpha * .30f);
        FoliaDraw.SoftDot(canvas, px, py, MathF.Max(1.6f, s * .065f), warm, alpha * .95f);
        // Second, slower moon on the tilted orbit.
        var b = time * -.34f + phase * 1.7f;
        var lx = MathF.Cos(b) * s * .82f;
        var ly = MathF.Sin(b) * s * .30f;
        var cx = lx * MathF.Cos(.92f) - ly * MathF.Sin(.92f);
        var cy = lx * MathF.Sin(.92f) + ly * MathF.Cos(.92f);
        FoliaDraw.SoftDot(canvas, cx, cy, MathF.Max(1.2f, s * .045f), tone, alpha * .80f);
    }

    private void DrawDashedSquare(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha, float time)
    {
        Span<float> pts = [-s, -s, s, -s, s, -s, s, s, s, s, -s, s, -s, s, -s, -s];
        for (var i = 0; i < 4; i++)
            DrawDashedLine(canvas, pts[i * 4], pts[i * 4 + 1], pts[i * 4 + 2], pts[i * 4 + 3], tone, 1.15f, alpha * .48f,
                4.2f, 4.2f, time * .9f);
        FoliaDraw.SoftDot(canvas, -s, -s, MathF.Max(1.2f, s * .16f), warm, alpha * .78f);
        FoliaDraw.SoftDot(canvas, s, s, MathF.Max(1.0f, s * .12f), tone, alpha * .65f);
    }

    private void DrawTiltedSquares(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha)
    {
        DrawSquare(canvas, 0, 0, s * .72f, .16f, tone, alpha * .16f, alpha * .32f, warm);
        DrawSquare(canvas, s * .52f, s * .40f, s * .44f, .52f, tone, alpha * .13f, alpha * .26f, warm);
        DrawSquare(canvas, -s * .46f, s * .38f, s * .34f, .06f, tone, alpha * .11f, alpha * .22f, warm);
    }

    private void DrawSquare(SKCanvas canvas, float x, float y, float half, float rotation, SKColor tone, float fillAlpha,
        float strokeAlpha, SKColor warm)
    {
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(rotation * 180f / MathF.PI);
        using (var fill = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tone, fillAlpha)
               })
        {
            canvas.DrawRect(new SKRect(-half, -half, half, half), fill);
        }

        using (var stroke = Stroke(tone, strokeAlpha, 1.0f))
            canvas.DrawRect(new SKRect(-half, -half, half, half), stroke);
        FoliaDraw.SoftDot(canvas, half, -half, MathF.Max(1.1f, half * .16f), warm, strokeAlpha * 1.8f);
        canvas.Restore();
    }

    private void DrawRingPair(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha, float time, float phase)
    {
        using (var outer = Stroke(tone, alpha * .36f, 1.15f))
            canvas.DrawCircle(0, 0, s, outer);
        using (var inner = Stroke(tone, alpha * .17f, .9f))
            canvas.DrawCircle(0, 0, s * .62f, inner);
        for (var k = 0; k < 4; k++)
        {
            var a = k * Tau / 4f + phase * .3f;
            FoliaDraw.Line(canvas, MathF.Cos(a) * s * 1.05f, MathF.Sin(a) * s * 1.05f, MathF.Cos(a) * s * 1.18f,
                MathF.Sin(a) * s * 1.18f, tone, 1f, alpha * .36f);
        }

        var ang = time * .33f + phase;
        FoliaDraw.Radial(canvas, MathF.Cos(ang) * s, MathF.Sin(ang) * s, s * .42f, warm, alpha * .28f);
        FoliaDraw.SoftDot(canvas, MathF.Cos(ang) * s, MathF.Sin(ang) * s, MathF.Max(1.5f, s * .08f), warm, alpha * .92f);
    }

    private void DrawArcMeter(SKCanvas canvas, float s, SKColor tone, SKColor warm, float alpha)
    {
        using (var track = Stroke(tone, alpha * .36f, 1.15f))
        {
            using var arc = new SKPath();
            arc.AddArc(new SKRect(-s, -s, s, s), 204f, 132f);
            canvas.DrawPath(arc, track);
        }

        using (var inner = Stroke(tone, alpha * .17f, .9f))
        {
            using var arc = new SKPath();
            arc.AddArc(new SKRect(-s * .86f, -s * .86f, s * .86f, s * .86f), 216f, 108f);
            canvas.DrawPath(arc, inner);
        }

        for (var k = 0; k <= 16; k++)
        {
            var deg = 208f + k * 7.7f;
            var a = deg * MathF.PI / 180f;
            var r0 = s * .92f;
            var r1 = s * (k % 2 == 0 ? 1.05f : .99f);
            FoliaDraw.Line(canvas, MathF.Cos(a) * r0, MathF.Sin(a) * r0, MathF.Cos(a) * r1, MathF.Sin(a) * r1, tone,
                1f, alpha * .40f);
        }

        ReadOnlySpan<float> ends = [204f, 336f];
        foreach (var deg in ends)
        {
            var a = deg * MathF.PI / 180f;
            FoliaDraw.SoftDot(canvas, MathF.Cos(a) * s, MathF.Sin(a) * s, MathF.Max(1.5f, s * .035f), warm, alpha * .82f);
        }
    }

    private void DrawConstellation(SKCanvas canvas, Constellation c, SKColor tone, SKColor warm, SKColor accent,
        float time, float elapsed, float fade, float energy, float treble)
    {
        var reveal = FoliaMath.Smooth(FoliaMath.Clamp01(((elapsed + .26f) - c.Delay) / c.Reveal));
        if (reveal <= .003f || fade <= .01f) return;
        var edges = c.EdgeA.Length;
        for (var e = 0; e < edges; e++)
        {
            var p = FoliaMath.Clamp01(reveal * (edges + 1.3f) - e);
            if (p <= 0) break;
            var a = c.EdgeA[e];
            var b = c.EdgeB[e];
            var ax = c.X[a] + MathF.Sin(time * .23f + c.Phase[a]) * 2.2f;
            var ay = c.Y[a] + MathF.Cos(time * .19f + c.Phase[a]) * 1.8f;
            var bx = c.X[b] + MathF.Sin(time * .23f + c.Phase[b]) * 2.2f;
            var by = c.Y[b] + MathF.Cos(time * .19f + c.Phase[b]) * 1.8f;
            FoliaDraw.Line(canvas, ax, ay, ax + (bx - ax) * p, ay + (by - ay) * p, FoliaMath.Mix(tone, accent, .22f),
                1.1f, fade * .46f * (.55f + .45f * reveal));
            if (p < .985f)
                FoliaDraw.SoftDot(canvas, ax + (bx - ax) * p, ay + (by - ay) * p, 1.6f, warm, fade * .72f);
        }

        for (var i = 0; i < c.X.Length; i++)
        {
            var appear = FoliaMath.Smooth(FoliaMath.Clamp01(reveal * (c.X.Length + 1.2f) - i));
            if (appear <= .012f) continue;
            var x = c.X[i] + MathF.Sin(time * .23f + c.Phase[i]) * 2.2f;
            var y = c.Y[i] + MathF.Cos(time * .19f + c.Phase[i]) * 1.8f;
            var tw = .60f + .40f * MathF.Sin(time * (1.0f + c.Bright[i] * 1.5f) + c.Phase[i] * 2.3f);
            tw = MathF.Min(1.3f, tw + treble * .26f + energy * .16f);
            var b = c.Bright[i];
            var r = 1.25f + b * 1.8f;
            var hot = b > .62f;
            var brightness = appear * fade * (.55f + .45f * tw);
            FoliaDraw.Radial(canvas, x, y, r * (hot ? 8f : 5f), hot ? warm : tone, brightness * (hot ? .40f : .22f));
            FoliaDraw.SoftDot(canvas, x, y, r, hot ? warm : FoliaMath.Mix(tone, warm, .35f), brightness * .95f);
            if (b > .72f)
            {
                var arm = r * (2.5f + 1.7f * tw);
                FoliaDraw.Line(canvas, x - arm, y, x + arm, y, warm, 1f, brightness * .55f);
                FoliaDraw.Line(canvas, x, y - arm, x, y + arm, warm, 1f, brightness * .55f);
            }
        }
    }

    private static void DrawSpark(SKCanvas canvas, float x, float y, float radius, SKColor color, float alpha, float rotation)
    {
        if (alpha <= .012f || radius <= .3f) return;
        FoliaDraw.Radial(canvas, x, y, radius * 3.4f, color, alpha * .38f);
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(rotation * 180f / MathF.PI);
        using var path = new SKPath();
        for (var i = 0; i < 8; i++)
        {
            var r = i % 2 == 0 ? radius : radius * .14f;
            var a = i * MathF.PI / 4f - MathF.PI / 2f;
            if (i == 0) path.MoveTo(MathF.Cos(a) * r, MathF.Sin(a) * r);
            else path.LineTo(MathF.Cos(a) * r, MathF.Sin(a) * r);
        }

        path.Close();
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(color, alpha) };
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    /// <summary>Screen-space viewfinder overlay: corner brackets, side registration crosses and top focus dashes.</summary>
    public void PaintOverlay(SKCanvas canvas, in FoliaFrame frame, float exit)
    {
        var p = frame.Palette;
        var color = LumiereTone.FrameLine(p, _light);
        var alpha = (_light ? .38f : .36f) * (1f - .45f * exit);
        if (alpha <= .01f) return;
        var padX = MathF.Max(30f, _w * .065f);
        var padY = MathF.Max(30f, _h * .085f);
        var unit = _min;
        var arm = unit * .046f;
        var line = MathF.Max(1.15f, unit / 620f);
        Span<(float X, float Y, float Sx, float Sy)> corners =
        [
            (padX, padY, 1, 1), (_w - padX, padY, -1, 1), (_w - padX, _h - padY, -1, -1), (padX, _h - padY, 1, -1)
        ];
        foreach (var c in corners)
        {
            FoliaDraw.Line(canvas, c.X, c.Y + c.Sy * arm, c.X, c.Y, color, line, alpha);
            FoliaDraw.Line(canvas, c.X, c.Y, c.X + c.Sx * arm, c.Y, color, line, alpha);
            FoliaDraw.SoftDot(canvas, c.X, c.Y, line * 1.25f, color, alpha * 1.15f);
        }

        var mark = unit * .012f;
        for (var side = 0; side < 2; side++)
        {
            var x = side == 0 ? padX : _w - padX;
            var y = _h * .5f;
            using (var ring = Stroke(color, alpha * .78f, line))
                canvas.DrawCircle(x, y, mark * .62f, ring);
            FoliaDraw.Line(canvas, x - mark, y, x + mark, y, color, line, alpha * .78f);
            FoliaDraw.Line(canvas, x, y - mark, x, y + mark, color, line, alpha * .78f);
        }

        var dashY = padY;
        for (var side = -1; side <= 1; side += 2)
        {
            for (var k = 0; k < 4; k++)
            {
                var x = _w * .5f + side * (unit * .095f + k * unit * .018f);
                FoliaDraw.Line(canvas, x, dashY, x + side * unit * .009f, dashY, color, line * .9f, alpha * .52f);
            }
        }
    }

    private static SKPaint Stroke(SKColor color, float alpha, float width) => new()
    {
        IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.2f, width),
        StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Color = FoliaMath.WithAlpha(color, alpha)
    };

    private static void DrawDashedLine(SKCanvas canvas, float x0, float y0, float x1, float y1, SKColor color, float width,
        float alpha, float dash, float gap, float phase)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length <= .01f) return;
        var ux = dx / length;
        var uy = dy / length;
        var period = dash + gap;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeCap = SKStrokeCap.Round,
            Color = FoliaMath.WithAlpha(color, alpha)
        };
        for (var start = -period + period * Math.Clamp(phase % 1f, 0f, 1f); start < length; start += period)
        {
            var a = MathF.Max(0f, start);
            var b = MathF.Min(length, start + dash);
            if (b - a < .6f) continue;
            canvas.DrawLine(x0 + ux * a, y0 + uy * a, x0 + ux * b, y0 + uy * b, paint);
        }
    }
}
