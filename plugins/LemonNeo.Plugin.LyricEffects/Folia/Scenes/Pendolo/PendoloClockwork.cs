using Avalonia.Media;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

internal sealed partial class PendoloArt
{
    /// <summary>Paints the complete escapement wheel: glass face, dial rings, hands, gear train, hub and focal pointer.</summary>
    private void PaintClockwork(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var driftX = motion.DriftX;
        var driftY = motion.DriftY;
        var hx = _layout.CenterX + driftX;
        var hy = _layout.CenterY + driftY;

        // Soft ambient pool under the dial so the clockwork sits in its own light.
        FoliaDraw.Radial(canvas, hx, hy, r * 1.72f, FoliaMath.Mix(pal.Shade, pal.Accent, 0.30f), pal.Light ? 0.12f : 0.30f, 1f);
        FoliaDraw.Radial(canvas, hx, hy, r * 1.05f, FoliaMath.Mix(pal.Accent, pal.Ink, 0.35f), (pal.Light ? 0.04f : 0.045f) + beat.Energy * 0.03f, 1f);

        PaintGlass(canvas, frame, beat, motion, hx, hy);

        // Local copy so the wave helper can capture it (an `in` parameter cannot be captured by a local function).
        var wave = beat;
        // Everything that moves with the wave: local helper that pushes a point radially and reports its light.
        (float X, float Y, float Light) Shift(float x, float y)
        {
            var dx = x - hx;
            var dy = y - hy;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            var push = wave.Push(dist);
            return (x + dx * push, y + dy * push, wave.Light(dist));
        }

        PaintDialRings(canvas, frame, beat, motion, hx, hy);
        PaintHands(canvas, frame, beat, motion, hx, hy);
        PaintMainWheel(canvas, frame, beat, motion, hx, hy);
        PaintPlanets(canvas, frame, beat, motion, hx, hy, Shift);
        PaintBalance(canvas, frame, beat, motion, hx, hy, Shift);
        PaintTransmission(canvas, frame, beat, motion, hx, hy, Shift);
        PaintHub(canvas, frame, beat, motion, hx, hy);
        PaintFocalAxis(canvas, frame, beat, motion, hx, hy);
    }

    private void PaintGlass(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var gr = _anchors.GlassR;
        var light = pal.Light;

        using var clip = new SKPath();
        clip.AddCircle(hx, hy, gr);
        canvas.Save();
        canvas.ClipPath(clip, antialias: true);

        // Translucent glass body: cool ink-tinted slate with a breath of theme accent, lifted by cover art when present.
        var center = light ? FoliaMath.Mix(pal.Paper, pal.Ink, 0.06f) : FoliaMath.Mix(FoliaMath.Mix(pal.Shade, pal.Ink, 0.17f), pal.Mint, 0.08f);
        var mid = light ? FoliaMath.Mix(pal.Paper, pal.Gold, 0.12f) : FoliaMath.Mix(FoliaMath.Mix(pal.Shade, pal.Ink, 0.10f), pal.Accent, 0.10f);
        var edge = light ? FoliaMath.Mix(pal.Paper, pal.Ink, 0.12f) : FoliaMath.Mix(pal.Shade, pal.Ink, 0.20f);
        using (var fill = new SKPaint { IsAntialias = true })
        {
            fill.Shader = SKShader.CreateRadialGradient(new SKPoint(hx - r * 0.16f, hy - r * 0.20f), gr * 1.5f,
                [
                    PendoloDraw.Alpha(center, light ? 0.62f : 0.82f),
                    PendoloDraw.Alpha(mid, light ? 0.52f : 0.70f),
                    PendoloDraw.Alpha(edge, light ? 0.56f : 0.78f)
                ], [0f, 0.58f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawCircle(hx, hy, gr + 1f, fill);
        }

        if (_artwork is not null)
        {
            var source = new SKRect(0, 0, _artwork.Width, _artwork.Height);
            var dest = new SKRect(hx - gr, hy - gr, hx + gr, hy + gr);
            using var imagePaint = new SKPaint
            {
                IsAntialias = true,
                Color = SKColors.White.WithAlpha((byte)MathF.Round((light ? 0.26f : 0.44f) * 255f))
            };
            canvas.DrawImage(_artwork, source, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), imagePaint);
            using var wash = new SKPaint { IsAntialias = true };
            wash.Shader = SKShader.CreateRadialGradient(new SKPoint(hx - r * 0.12f, hy - r * 0.16f), gr * 1.25f,
                [PendoloDraw.Alpha(center, light ? 0.24f : 0.20f), PendoloDraw.Alpha(mid, light ? 0.36f : 0.34f), PendoloDraw.Alpha(edge, light ? 0.52f : 0.58f)],
                [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawCircle(hx, hy, gr + 1f, wash);
        }

        PaintGlassInterior(canvas, frame, beat, motion, hx, hy, gr);
        canvas.Restore();

        // Glass rim: hairline, inner glow ring and two polished highlight arcs.
        var rimLight = beat.Energy;
        PendoloDraw.Arc(canvas, hx, hy, gr, 0f, 360f, FoliaMath.Mix(pal.Ink, PendoloInk.Hot(pal), 0.22f + 0.35f * rimLight),
            MathF.Max(1.0f, r * 0.0046f), (light ? 0.62f : 0.54f) + rimLight * 0.12f);
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.982f, 0f, 360f, PendoloInk.Gold(pal, 0.30f + rimLight * 0.20f), MathF.Max(0.7f, r * 0.0026f), 1f);
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.948f, 196f, 92f, PendoloInk.Hot(pal), MathF.Max(1.1f, r * 0.0056f), 0.24f + rimLight * 0.16f, MathF.Max(1.3f, r * 0.010f));
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.948f, 196f, 92f, PendoloInk.Hot(pal), MathF.Max(0.7f, r * 0.0028f), 0.56f + rimLight * 0.18f);
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.955f, -62f, 70f, PendoloInk.Ink(pal, light ? 0.32f : 0.38f), MathF.Max(1.3f, r * 0.0064f), 1f, MathF.Max(1.8f, r * 0.014f));
        PendoloDraw.Arc(canvas, hx, hy, gr * 0.955f, -62f, 70f, PendoloInk.Ink(pal, 0.48f), MathF.Max(0.7f, r * 0.0029f), 1f);
    }

    private void PaintDialRings(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var light = pal.Light;
        var ink = pal.Ink;
        var hot = PendoloInk.Hot(pal);
        var tickLight = FoliaMath.Clamp01(beat.TickLight);
        var outerLight = FoliaMath.Clamp01(beat.OuterLight);

        // Concentric guide rings: the outer two are the tick dial (1.15R) and the outermost dial (1.40R).
        var rings = new (float Radius, float Alpha, float Width)[]
        {
            (r * 0.30f, 0.16f, 1.0f),
            (r * 0.60f, 0.11f, 1.0f),
            (r * 0.85f, 0.12f, 1.0f),
            (r * 1.15f, 0.28f, 1.2f),
            (r * 1.40f, 0.20f, 1.1f)
        };
        foreach (var ring in rings)
        {
            var lit = ring.Radius > r * 1.3f ? outerLight : ring.Radius > r * 1.1f ? tickLight : 0f;
            var color = FoliaMath.Mix(ink, hot, lit * 0.85f);
            var alpha = (light ? 0.9f : 1f) * (ring.Alpha + lit * 0.40f);
            PendoloDraw.Arc(canvas, hx, hy, ring.Radius, 0f, 360f, color, MathF.Max(0.75f, r * 0.0027f) * ring.Width, alpha);
        }

        // A second hairline outside the outermost dial gives the dial a bezel.
        PendoloDraw.Arc(canvas, hx, hy, r * 1.432f, 0f, 360f, FoliaMath.Mix(ink, hot, outerLight * 0.7f), MathF.Max(0.65f, r * 0.0020f), 0.12f + outerLight * 0.20f);

        // 60 ticks around the lyric ring (1.15R): every fifth is a longer, gilded hour tick.
        var tickR = r * 1.15f;
        var tickRot = motion.TickRotation;
        var majorLen = MathF.Max(5f, r * 0.038f);
        var minorLen = MathF.Max(3f, r * 0.019f);
        var tickWidth = MathF.Max(0.9f, r * 0.0028f);
        var glowWidth = MathF.Max(2f, r * 0.0075f);
        var majorColor = FoliaMath.Mix(FoliaMath.Mix(ink, pal.Gold, 0.55f), hot, tickLight * 0.9f);
        var minorColor = FoliaMath.Mix(FoliaMath.Mix(ink, pal.Gold, 0.22f), hot, tickLight * 0.75f);
        using (var glow = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeWidth = glowWidth,
            Color = PendoloDraw.Alpha(hot, tickLight * (light ? 0.22f : 0.42f)),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.6f, r * 0.016f))
        })
        using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = tickWidth })
        {
            if (tickLight > 0.04f)
            {
                for (var i = 0; i < 60; i++)
                {
                    var a = i * FoliaMath.Tau / 60f + tickRot;
                    var len = i % 5 == 0 ? majorLen : minorLen;
                    var c = MathF.Cos(a);
                    var s = MathF.Sin(a);
                    canvas.DrawLine(hx + tickR * c, hy + tickR * s, hx + (tickR + len * 1.1f) * c, hy + (tickR + len * 1.1f) * s, glow);
                }
            }

            for (var i = 0; i < 60; i++)
            {
                var a = i * FoliaMath.Tau / 60f + tickRot;
                var major = i % 5 == 0;
                var len = major ? majorLen : minorLen;
                paint.StrokeWidth = tickWidth * (major ? 1.45f : 0.9f);
                paint.Color = PendoloDraw.Alpha(major ? majorColor : minorColor, (major ? 0.64f : 0.36f) + tickLight * (major ? 0.28f : 0.30f));
                var c = MathF.Cos(a);
                var s = MathF.Sin(a);
                canvas.DrawLine(hx + tickR * c, hy + tickR * s, hx + (tickR + len) * c, hy + (tickR + len) * s, paint);
            }
        }

        // Lit dial rings when the beat wave crosses them (plus a soft glow fed by the bass envelope).
        if (tickLight > 0.025f && !light)
        {
            PendoloDraw.Arc(canvas, hx, hy, tickR, 0f, 360f, hot, MathF.Max(2.2f, r * 0.009f), tickLight * 0.26f, MathF.Max(2f, r * 0.016f));
            PendoloDraw.Arc(canvas, hx, hy, tickR, 0f, 360f, hot, MathF.Max(0.9f, r * 0.0030f), tickLight * 0.54f);
        }

        // Outermost 1.40R dial: 60 fine ticks with 12 bolder hour marks.
        var outerR = r * 1.40f;
        var outerRot = motion.OuterRotation;
        using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round })
        {
            for (var i = 0; i < 60; i++)
            {
                var a = i * FoliaMath.Tau / 60f + outerRot;
                var major = i % 5 == 0;
                var len = major ? MathF.Max(5f, r * 0.034f) : MathF.Max(2f, r * 0.013f);
                paint.StrokeWidth = MathF.Max(0.75f, r * 0.0024f) * (major ? 1.55f : 0.9f);
                paint.Color = PendoloDraw.Alpha(FoliaMath.Mix(FoliaMath.Mix(ink, pal.Gold, major ? 0.5f : 0.15f), hot, outerLight * 0.8f), (major ? 0.40f : 0.20f) + outerLight * (major ? 0.40f : 0.26f));
                var c = MathF.Cos(a);
                var s = MathF.Sin(a);
                canvas.DrawLine(hx + outerR * c, hy + outerR * s, hx + (outerR + len) * c, hy + (outerR + len) * s, paint);
            }
        }

        if (outerLight > 0.03f && !light)
        {
            PendoloDraw.Arc(canvas, hx, hy, r * 1.46f, 0f, 360f, hot, MathF.Max(2.4f, r * 0.010f), outerLight * 0.18f, MathF.Max(2.4f, r * 0.018f));
            PendoloDraw.Arc(canvas, hx, hy, outerR, 0f, 360f, hot, MathF.Max(0.9f, r * 0.0030f), outerLight * 0.46f);
        }

        // Hour diamonds between the two dials (the 3 o'clock marker is left out so the pointer has a clean runway).
        for (var i = 0; i < 12; i++)
        {
            if (i == 3) continue;
            var a = i * FoliaMath.Tau / 12f - MathF.PI * 0.5f + motion.TickRotation * 0.55f;
            var rr = r * 1.272f;
            var major = i % 3 == 0;
            var size = r * (major ? 0.0115f : 0.0075f);
            PendoloDraw.Diamond(canvas, hx + rr * MathF.Cos(a), hy + rr * MathF.Sin(a), size, size * (major ? 1.9f : 1.5f),
                FoliaMath.Mix(FoliaMath.Mix(ink, pal.Gold, 0.55f), hot, (tickLight + outerLight) * 0.4f),
                (major ? 0.48f : 0.28f) + (tickLight + outerLight) * 0.22f);
        }

        PaintArcCaptions(canvas, frame, beat, motion, hx, hy);
    }

    private void PaintArcCaptions(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        if (_captionFont is null || _microFont is null || r < 70f) return;
        var t = motion.Time;
        var ink = pal.Ink;
        var gold = pal.Gold;
        var captionRadius = r * 0.722f;

        // Dial lettering on the glass, like a watchmaker's signature.
        PendoloArcText.Draw(canvas, _captionFont, "TEMPUS  ·  时计  ·  ESCAPEMENT", hx, hy, captionRadius,
            MathF.PI * 0.5f + MathF.Sin(t * 0.11f) * 0.025f, increasing: false,
            FoliaMath.Mix(ink, gold, 0.42f), (pal.Light ? 0.54f : 0.46f) + beat.Energy * 0.10f, _captionFont.Size * 0.32f);
        PendoloArcText.Draw(canvas, _microFont, "HOROLOGIUM  ·  机芯", hx, hy, r * 0.72f,
            -2.28f, increasing: true, FoliaMath.Mix(ink, gold, 0.30f), pal.Light ? 0.46f : 0.38f, _microFont.Size * 0.34f);
        PendoloArcText.Draw(canvas, _microFont, "No. 07  ·  MMXXVI", hx, hy, r * 0.72f,
            0.42f, increasing: false, FoliaMath.Mix(ink, gold, 0.30f), pal.Light ? 0.42f : 0.32f, _microFont.Size * 0.30f);

        // Fine degree ticks just inside the main wheel for an instrument-panel feel.
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        var baseAngle = motion.Escapement * 0.5f;
        for (var i = 0; i < 72; i++)
        {
            var a = i * FoliaMath.Tau / 72f + baseAngle;
            var longTick = i % 6 == 0;
            var r0 = r * 0.47f;
            var r1 = r * (longTick ? 0.505f : 0.488f);
            paint.StrokeWidth = MathF.Max(0.7f, r * 0.0024f);
            paint.Color = PendoloInk.Ink(pal, (longTick ? 0.30f : 0.16f) + beat.Energy * 0.06f);
            canvas.DrawLine(hx + r0 * MathF.Cos(a), hy + r0 * MathF.Sin(a), hx + r1 * MathF.Cos(a), hy + r1 * MathF.Sin(a), paint);
        }
    }

    private void PaintHands(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var hot = PendoloInk.Hot(pal);
        var energy = beat.Energy;
        var ink = pal.Ink;
        var gold = pal.Gold;

        // Hour and minute hands are faint, elegant and lie beneath the gear outlines.
        PendoloGears.Hand(canvas, hx, hy, motion.HourAngle, r * 0.43f, r * 0.07f, r * 0.026f,
            FoliaMath.Mix(ink, gold, 0.35f), pal.Light ? 0.50f : 0.44f, hot, 0f);
        PendoloGears.Hand(canvas, hx, hy, motion.MinuteAngle, r * 0.64f, r * 0.095f, r * 0.019f,
            FoliaMath.Mix(ink, gold, 0.58f), pal.Light ? 0.58f : 0.54f, hot, energy * 0.08f);
        PendoloGears.Hand(canvas, hx, hy, motion.SecondAngle, r * 0.79f, r * 0.19f, r * 0.008f,
            PendoloInk.Gold(pal, 0.9f), 0.84f, hot, 0.20f + energy * 0.24f);
        var seconds = motion.SecondAngle;
        var tipX = hx + MathF.Cos(seconds) * r * 0.79f;
        var tipY = hy + MathF.Sin(seconds) * r * 0.79f;
        FoliaDraw.SoftDot(canvas, tipX, tipY, MathF.Max(1.0f, r * 0.008f), hot, 0.72f + energy * 0.18f);
        PendoloDraw.Diamond(canvas, tipX, tipY, MathF.Max(1.6f, r * 0.011f), MathF.Max(1.6f, r * 0.011f), hot, 0.88f);
    }

    private void PaintMainWheel(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var light = pal.Light;
        var esc = motion.Escapement;
        var energy = beat.Energy;
        var waveLight = MathF.Max(MathF.Max(beat.Light(r * 0.95f), beat.Light(r * 0.60f) * 0.8f), beat.Light(r * 0.25f) * 0.7f);
        var hot = PendoloInk.Hot(pal);
        var ink = pal.Ink;

        // Main escapement gear: the dominant toothed rim, a cool champagne wireframe filled with a breath of accent.
        var rimTone = FoliaMath.Mix(FoliaMath.Mix(ink, pal.Gold, 0.42f), pal.Accent, 0.12f);
        var rim = PendoloInk.Lit(rimTone, pal, waveLight * 0.8f + energy * 0.10f);
        PendoloGears.Gear(canvas, _gearKit.Main, hx, hy, esc, 1f, rim, MathF.Max(1.25f, r * 0.0044f), light ? 0.90f : 0.84f,
            pal.Accent, (light ? 0.05f : 0.075f) + energy * 0.022f, hot, waveLight * 0.22f + energy * 0.05f);

        // Spoked inner ring, bevel lines, guilloche engraving and rivets.
        PendoloGears.Spoked(canvas, hx, hy, r * 0.20f, r * 0.85f, 6, esc,
            FoliaMath.Mix(ink, hot, waveLight * 0.5f), MathF.Max(1.0f, r * 0.0034f), 0.50f + waveLight * 0.24f + energy * 0.03f,
            FoliaMath.Mix(ink, pal.Gold, 0.35f), 0.32f + waveLight * 0.14f, 0f, ink);
        PendoloDraw.Arc(canvas, hx, hy, r * 0.88f, 0f, 360f, FoliaMath.Mix(ink, hot, waveLight * 0.6f), MathF.Max(0.7f, r * 0.0024f), 0.22f + waveLight * 0.16f);
        PendoloDraw.Arc(canvas, hx, hy, r * 0.92f, 0f, 360f, FoliaMath.Mix(ink, hot, waveLight * 0.6f), MathF.Max(0.6f, r * 0.0020f), 0.12f + waveLight * 0.12f);
        PendoloGears.Guilloche(canvas, hx, hy, r * 0.62f, r * 0.83f, 48, esc, FoliaMath.Mix(ink, hot, energy * 0.2f), 0.15f + energy * 0.04f, ink, 0.075f);
        PendoloGears.Rivets(canvas, hx, hy, r * 0.96f, 12, esc, FoliaMath.Mix(ink, pal.Gold, 0.42f), 0.40f + energy * 0.06f, MathF.Max(1.2f, r * 0.0052f));

        // A polished arc on the inside of the rim catches the light as the wheel turns.
        var arcStart = esc * 180f / MathF.PI + 118f;
        PendoloDraw.Arc(canvas, hx, hy, r * 0.965f, arcStart, 64f, hot, MathF.Max(1.2f, r * 0.0048f), 0.26f + energy * 0.12f, MathF.Max(1.4f, r * 0.010f));
        PendoloDraw.Arc(canvas, hx, hy, r * 0.965f, arcStart, 64f, hot, MathF.Max(0.7f, r * 0.0024f), 0.48f + energy * 0.14f);
    }

    private delegate (float X, float Y, float Light) ShiftDelegate(float x, float y);

    private void PaintPlanets(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy, ShiftDelegate shift)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var energy = beat.Energy;
        var hot = PendoloInk.Hot(pal);
        var ink = pal.Ink;
        for (var i = 0; i < 3; i++)
        {
            var orbit = motion.Escapement * 0.42f + i * FoliaMath.Tau / 3f + 0.35f;
            var px = hx + _anchors.OrbitR * MathF.Cos(orbit);
            var py = hy + _anchors.OrbitR * MathF.Sin(orbit);
            var (x, y, waveLight) = shift(px, py);
            var spin = -motion.Escapement * 2.6f + i * 0.62f + motion.Time * 0.07f;
            var tone = PendoloInk.Lit(FoliaMath.Mix(ink, pal.Gold, 0.16f), pal, waveLight * 0.6f);
            PendoloGears.Gear(canvas, _gearKit.Planet, x, y, spin, 1f, tone, MathF.Max(0.95f, r * 0.0032f), 0.56f + waveLight * 0.30f + energy * 0.04f,
                pal.Accent, (pal.Light ? 0.02f : 0.04f) + energy * 0.012f, hot, waveLight * 0.24f);
            PendoloGears.Jewel(canvas, x, y, MathF.Max(2.0f, r * 0.011f), MathF.Max(1.2f, r * 0.0065f), pal.Gold, pal.Gold,
                0.62f + energy * 0.12f, 0.52f + energy * 0.10f);
        }
    }

    private void PaintBalance(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy, ShiftDelegate shift)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var energy = beat.Energy;
        var hot = PendoloInk.Hot(pal);
        var ink = pal.Ink;
        var (bx, by, waveLight) = shift(_anchors.BalanceX + motion.DriftX, _anchors.BalanceY + motion.DriftY);
        var br = _anchors.BalanceR;

        var tone = PendoloInk.Lit(FoliaMath.Mix(pal.Gold, ink, 0.24f), pal, waveLight * 0.7f + energy * 0.10f);
        PendoloGears.Gear(canvas, _gearKit.Balance, bx, by, motion.BalanceAngle, 1f, tone, MathF.Max(1.25f, r * 0.0044f), 0.88f,
            pal.Accent, (pal.Light ? 0.05f : 0.075f) + energy * 0.02f, hot, waveLight * 0.26f + energy * 0.08f);
        PendoloDraw.Arc(canvas, bx, by, br * 0.52f, 0f, 360f, FoliaMath.Mix(ink, pal.Gold, 0.45f), MathF.Max(1.0f, r * 0.0034f), 0.42f + waveLight * 0.20f);
        PendoloDraw.Arc(canvas, bx, by, br * 0.57f, 0f, 360f, FoliaMath.Mix(ink, pal.Gold, 0.30f), MathF.Max(0.65f, r * 0.0022f), 0.24f);

        // Spiral hairspring that breathes with the bass and the beat.
        PendoloGears.Hairspring(canvas, _gearKit.Hairspring, bx, by, motion.HairRotation,
            FoliaMath.Mix(pal.Gold, hot, 0.32f + energy * 0.20f), MathF.Max(0.8f, r * 0.0026f), 0.54f + energy * 0.10f,
            hot, 0.10f + energy * 0.14f);

        // Theme emblem: a delicate five-point star at the balance's centre (the reference's DOM icon).
        PendoloDraw.Star(canvas, bx, by, MathF.Max(6f, r * 0.052f), MathF.Max(2.6f, r * 0.022f), 5, -MathF.PI * 0.5f + motion.BalancePhase * 0.08f,
            FoliaMath.Mix(pal.Gold, hot, 0.4f + energy * 0.3f), 0.62f + energy * 0.14f, MathF.Max(0.9f, r * 0.0032f));
        PendoloGears.Jewel(canvas, bx, by, MathF.Max(2.3f, r * 0.011f), MathF.Max(1.3f, r * 0.0065f), pal.Gold, pal.Gold, 0.74f + energy * 0.12f, 0.58f);
    }

    private void PaintTransmission(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy, ShiftDelegate shift)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var energy = beat.Energy;
        var hot = PendoloInk.Hot(pal);
        var ink = pal.Ink;

        // Transmission gear: big, lower-centre, turns against the seconds gear and jolts on every beat.
        var (tx, ty, tLight) = shift(_anchors.TransX + motion.DriftX, _anchors.TransY + motion.DriftY);
        var tr = _anchors.TransR;
        var transTone = PendoloInk.Lit(FoliaMath.Mix(ink, pal.Gold, 0.18f), pal, tLight * 0.7f + energy * 0.08f);
        PendoloGears.Gear(canvas, _gearKit.Trans, tx, ty, motion.TransAngle, 1f, transTone, MathF.Max(1.1f, r * 0.0038f), 0.70f + tLight * 0.24f + energy * 0.03f,
            pal.Accent, (pal.Light ? 0.025f : 0.045f) + energy * 0.015f, hot, tLight * 0.24f + energy * 0.03f);
        PendoloGears.Spoked(canvas, tx, ty, tr * 0.25f, tr * 0.85f, 5, motion.TransAngle,
            FoliaMath.Mix(ink, hot, tLight * 0.5f), MathF.Max(0.92f, r * 0.0030f), 0.50f + tLight * 0.24f,
            FoliaMath.Mix(ink, pal.Gold, 0.30f), 0.32f + tLight * 0.14f, 0f, ink);
        PendoloGears.Geneva(canvas, tx, ty, tr * 0.80f, motion.TransAngle, FoliaMath.Mix(ink, hot, tLight * 0.3f), 0.14f + tLight * 0.08f);
        PendoloGears.Jewel(canvas, tx, ty, MathF.Max(2.1f, r * 0.010f), MathF.Max(1.2f, r * 0.006f), pal.Gold, pal.Gold, 0.68f + energy * 0.1f, 0.54f);

        // Seconds gear: smaller, to the right of the transmission gear, ratchets one tooth per second.
        var (sx, sy, sLight) = shift(_anchors.SecondX + motion.DriftX, _anchors.SecondY + motion.DriftY);
        var sr = _anchors.SecondR;
        var secondTone = PendoloInk.Lit(FoliaMath.Mix(pal.Gold, ink, 0.26f), pal, sLight * 0.7f + energy * 0.10f);
        PendoloGears.Gear(canvas, _gearKit.Second, sx, sy, motion.SecondAngle, 1f, secondTone, MathF.Max(1.05f, r * 0.0036f), 0.84f + sLight * 0.12f,
            pal.Accent, (pal.Light ? 0.04f : 0.06f) + energy * 0.02f, hot, sLight * 0.26f + energy * 0.06f);
        PendoloGears.Spoked(canvas, sx, sy, sr * 0.28f, sr * 0.76f, 4, -motion.SecondAngle,
            FoliaMath.Mix(ink, hot, sLight * 0.5f), MathF.Max(0.8f, r * 0.0026f), 0.48f + sLight * 0.22f,
            FoliaMath.Mix(ink, pal.Gold, 0.30f), 0.30f + sLight * 0.10f, 0f, ink);
        PendoloGears.Jewel(canvas, sx, sy, MathF.Max(1.9f, r * 0.0085f), MathF.Max(1.05f, r * 0.0049f), pal.Gold, pal.Gold, 0.68f + energy * 0.10f, 0.54f);

        // Idler pinion meshing between the two.
        var (ix, iy, iLight) = shift(_anchors.IdlerX + motion.DriftX, _anchors.IdlerY + motion.DriftY);
        var ir = _anchors.IdlerR;
        PendoloGears.Gear(canvas, _gearKit.Idler, ix, iy, motion.Escapement * 2.2f, 1f,
            PendoloInk.Lit(FoliaMath.Mix(ink, pal.Gold, 0.15f), pal, iLight * 0.6f), MathF.Max(0.85f, r * 0.0027f), 0.52f + iLight * 0.26f,
            0, 0, hot, iLight * 0.22f + energy * 0.03f);
        PendoloDraw.Arc(canvas, ix, iy, ir * 0.45f, 0f, 360f, PendoloInk.Ink(pal, 0.34f + iLight * 0.16f), MathF.Max(0.65f, r * 0.0020f), 1f);
        PendoloGears.Jewel(canvas, ix, iy, MathF.Max(1.6f, r * 0.0062f), MathF.Max(0.9f, r * 0.0035f), pal.Gold, pal.Gold, 0.58f + energy * 0.1f, 0.44f);
    }

    private void PaintHub(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var energy = beat.Energy;
        var hot = PendoloInk.Hot(pal);
        var hubLight = MathF.Max(beat.Light(r * 0.14f), energy * 0.16f);
        var tone = PendoloInk.Lit(FoliaMath.Mix(pal.Accent, pal.Gold, 0.52f), pal, hubLight * 0.8f);
        PendoloGears.Gear(canvas, _gearKit.Sun, hx, hy, -motion.Escapement * 2.4f, 1f, tone, MathF.Max(1.3f, r * 0.0048f), 0.88f,
            pal.Accent, (pal.Light ? 0.07f : 0.09f) + energy * 0.02f, hot, hubLight * 0.28f + energy * 0.12f);
        PendoloDraw.Arc(canvas, hx, hy, r * 0.125f, 0f, 360f, FoliaMath.Mix(pal.Ink, pal.Gold, 0.6f), MathF.Max(0.9f, r * 0.0028f), 0.44f + energy * 0.10f);
        PendoloDraw.Arc(canvas, hx, hy, r * 0.066f, 0f, 360f, pal.Gold, MathF.Max(0.75f, r * 0.0024f), 0.42f + energy * 0.12f);
        PendoloGears.Jewel(canvas, hx, hy, MathF.Max(2.4f, r * 0.012f), MathF.Max(1.4f, r * 0.0068f), hot, pal.Gold, 0.84f, 0.62f + energy * 0.12f);
    }

    private void PaintFocalAxis(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var hot = PendoloInk.Hot(pal);
        var energy = beat.Energy;
        var light = pal.Light;
        var end = _layout.LyricRadius - MathF.Max(10f, r * 0.048f) + energy * r * 0.014f;
        var start = r * 0.84f;
        var x0 = hx + start;
        var x1 = hx + end;
        var alpha = 0.78f + energy * 0.14f;

        // Glow, shaft and arrowhead of the escapement pointer that aims at the focal lyric.
        FoliaDraw.GlowLine(canvas, x0, hy, x1, hy, hot, MathF.Max(1.8f, r * 0.009f), (light ? 0.22f : 0.38f) * alpha);
        using (var shaft = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
            StrokeWidth = MathF.Max(1.2f, r * 0.0044f), Color = PendoloDraw.Alpha(FoliaMath.Mix(hot, pal.Gold, 0.35f), alpha)
        })
        {
            canvas.DrawLine(x0, hy, x1, hy, shaft);
        }

        // Three little distance marks along the runway.
        using (var marks = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = MathF.Max(0.85f, r * 0.0028f), Color = PendoloInk.Gold(pal, 0.42f + energy * 0.16f) })
        {
            for (var i = 1; i <= 3; i++)
            {
                var mx = hx + FoliaMath.Lerp(start, end, i / 4f);
                var half = r * (i == 2 ? 0.015f : 0.009f);
                canvas.DrawLine(mx, hy - half, mx, hy + half, marks);
            }
        }

        // Arrowhead and origin pin.
        var head = MathF.Max(5f, r * 0.026f);
        var halfH = MathF.Max(2.6f, r * 0.0125f);
        using (var headPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = PendoloDraw.Alpha(FoliaMath.Mix(hot, pal.Ink, 0.12f), 0.96f) })
        {
            using var path = new SKPath();
            path.MoveTo(x1 + head, hy);
            path.LineTo(x1 - head * 0.35f, hy - halfH);
            path.LineTo(x1 - head * 0.05f, hy);
            path.LineTo(x1 - head * 0.35f, hy + halfH);
            path.Close();
            canvas.DrawPath(path, headPaint);
        }

        FoliaDraw.SoftDot(canvas, x0, hy, MathF.Max(1.3f, r * 0.008f), hot, 0.80f + energy * 0.15f);
        PendoloDraw.Diamond(canvas, x0, hy, MathF.Max(1.8f, r * 0.011f), MathF.Max(1.8f, r * 0.011f), hot, 0.86f);
    }
}
