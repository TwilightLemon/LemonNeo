using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

internal sealed partial class PendoloArt
{
    /// <summary>
    /// Beat halo that grows out of the hub with the shockwave. It sits above the clockwork but below the lyric, so the
    /// expanding band lights the wheel without ever washing out the text.
    /// </summary>
    private void PaintWaveUnder(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var light = pal.Light;
        var hx = _layout.CenterX + motion.DriftX;
        var hy = _layout.CenterY + motion.DriftY;
        var hot = PendoloInk.Hot(pal);
        var glow = PendoloInk.Glow(pal);
        var energy = beat.Energy;

        // Steady hub breathing fed by the bass envelope and word pulses.
        FoliaDraw.Radial(canvas, hx, hy, r * (0.50f + 0.16f * energy), FoliaMath.Mix(glow, hot, 0.35f), (light ? 0.06f : 0.07f) + energy * 0.05f, 1f);
        if (light)
        {
            // On light themes the halo would tint the paper; keep only a faint warm glow near the hub.
            FoliaDraw.Radial(canvas, hx, hy, r * 0.9f, pal.Gold, 0.05f + energy * 0.06f, 1f);
            return;
        }

        if (!beat.WaveActive || beat.HaloOpacity <= 0.006f) return;
        var reach = MathF.Max(1f, beat.WaveRadius + beat.WaveBand);
        var inner = FoliaMath.Clamp01((beat.WaveRadius - beat.WaveBand) / reach);
        var peak = FoliaMath.Clamp01(beat.WaveRadius / reach);
        var sA = Math.Clamp(inner, 0.015f, 0.84f);
        var sB = Math.Clamp((inner + peak) * 0.5f, sA + 0.02f, 0.93f);
        var sC = Math.Clamp(peak, sB + 0.02f, 0.965f);
        var aPeak = beat.HaloOpacity * 0.24f;
        var tint = FoliaMath.Mix(glow, hot, 0.4f);
        using var halo = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
        halo.Shader = SKShader.CreateRadialGradient(new SKPoint(hx, hy), reach,
            [
                PendoloDraw.Alpha(tint, 0f), PendoloDraw.Alpha(tint, aPeak * 0.08f), PendoloDraw.Alpha(tint, aPeak * 0.36f),
                PendoloDraw.Alpha(tint, aPeak), PendoloDraw.Alpha(tint, 0f)
            ], [0f, sA, sB, sC, 1f], SKShaderTileMode.Clamp);
        canvas.DrawCircle(hx, hy, reach, halo);
    }

    /// <summary>Shock ring, hub and jewel flares and meshing sparks, drawn over the lyric and gear train.</summary>
    private void PaintWaveOver(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var light = pal.Light;
        var hx = _layout.CenterX + motion.DriftX;
        var hy = _layout.CenterY + motion.DriftY;
        var hot = PendoloInk.Hot(pal);
        var glow = PendoloInk.Glow(pal);
        var energy = beat.Energy;
        var blend = PendoloInk.Additive(pal);

        var wave = beat;
        (float X, float Y, float Light) Shifted(float x, float y)
        {
            var dx = x - hx;
            var dy = y - hy;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            var push = wave.Push(dist);
            return (x + dx * push, y + dy * push, wave.Light(dist));
        }

        // Shock ring at the crest of the lens, with a soft bloom and a faint echo behind it.
        if (beat.WaveActive && beat.WaveRadius > 2f && beat.WaveRadius < _layout.MaxWaveReach + r * 0.25f)
        {
            var ringAlpha = beat.HaloOpacity * MathF.Min(1f, beat.WaveStrength * 1.35f + 0.18f);
            var wr = beat.WaveRadius;
            using (var soft = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(2.6f, r * 0.022f), BlendMode = blend,
                Color = PendoloDraw.Alpha(glow, ringAlpha * (light ? 0.14f : 0.24f)),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(4f, r * 0.065f))
            })
            {
                canvas.DrawCircle(hx, hy, wr, soft);
            }

            using (var line = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1.0f, r * 0.0033f), BlendMode = blend,
                Color = PendoloDraw.Alpha(FoliaMath.Mix(hot, pal.Ink, 0.12f), ringAlpha * (light ? 0.22f : 0.44f))
            })
            {
                canvas.DrawCircle(hx, hy, wr, line);
            }

            using (var echo = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(0.8f, r * 0.0021f), BlendMode = blend,
                Color = PendoloDraw.Alpha(glow, ringAlpha * (light ? 0.08f : 0.15f))
            })
            {
                canvas.DrawCircle(hx, hy, MathF.Max(1.5f, wr - r * 0.078f), echo);
            }
        }

        // Hub flare: white-hot star on strong beats, a soft ember otherwise.
        var flare = FoliaMath.Clamp01(energy * 0.50f + beat.Beat * 0.40f + beat.Pulse * 0.12f);
        if (flare > 0.02f)
        {
            var radius = r * (0.14f + 0.16f * flare);
            if (!light)
            {
                using var halo = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
                halo.Shader = SKShader.CreateRadialGradient(new SKPoint(hx, hy), radius,
                    [
                        PendoloDraw.Alpha(FoliaMath.Mix(hot, SKColors.White, 0.35f), flare * 0.32f),
                        PendoloDraw.Alpha(glow, flare * 0.16f), PendoloDraw.Alpha(glow, 0f)
                    ], [0f, 0.42f, 1f], SKShaderTileMode.Clamp);
                canvas.DrawCircle(hx, hy, radius, halo);
            }

            PendoloDraw.Sparkle(canvas, hx, hy, r * (0.055f + 0.105f * flare), FoliaMath.Mix(hot, SKColors.White, 0.28f),
                (light ? 0.28f : 0.30f) + 0.32f * flare, core: true);
        }

        // Jewel flares at every bearing (hub handled above).
        void JewelFlare(float x, float y, float size, float weight)
        {
            var (gx, gy, waveLight) = Shifted(x, y);
            var f = FoliaMath.Clamp01(flare * weight + waveLight * 0.55f);
            if (f <= 0.03f) return;
            var radius = size * (0.72f + 1.05f * f);
            if (!light)
            {
                using var halo = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
                halo.Shader = SKShader.CreateRadialGradient(new SKPoint(gx, gy), radius,
                    [
                        PendoloDraw.Alpha(FoliaMath.Mix(hot, SKColors.White, 0.30f), f * 0.30f),
                        PendoloDraw.Alpha(glow, f * 0.13f), PendoloDraw.Alpha(glow, 0f)
                    ], [0f, 0.40f, 1f], SKShaderTileMode.Clamp);
                canvas.DrawCircle(gx, gy, radius, halo);
            }

            PendoloDraw.Sparkle(canvas, gx, gy, radius * 0.62f, hot, (light ? 0.22f : 0.24f) + 0.28f * f, core: true);
        }

        JewelFlare(_anchors.BalanceX + motion.DriftX, _anchors.BalanceY + motion.DriftY, r * 0.15f, 0.62f);
        JewelFlare(_anchors.TransX + motion.DriftX, _anchors.TransY + motion.DriftY, r * 0.10f, 0.46f);
        JewelFlare(_anchors.SecondX + motion.DriftX, _anchors.SecondY + motion.DriftY, r * 0.075f, 0.44f);
        JewelFlare(_anchors.IdlerX + motion.DriftX, _anchors.IdlerY + motion.DriftY, r * 0.06f, 0.34f);
        for (var i = 0; i < 3; i++)
        {
            var orbit = motion.Escapement * 0.42f + i * FoliaMath.Tau / 3f + 0.35f;
            JewelFlare(hx + _anchors.OrbitR * MathF.Cos(orbit), hy + _anchors.OrbitR * MathF.Sin(orbit), r * 0.065f, 0.28f);
        }

        PaintSparks(canvas, frame, beat, motion, hx, hy);
    }

    private void PaintSparks(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion, float hx, float hy)
    {
        var pal = frame.Palette;
        var r = _layout.Radius;
        var age = beat.WaveAge;
        if (frame.ReduceMotion || pal.Light || !beat.WaveActive || !beat.Signal || age < 0f || age > 0.6f || beat.WaveGain < 0.22f)
            return;

        var driftX = motion.DriftX;
        var driftY = motion.DriftY;
        var scale = FoliaMath.Clamp(_layout.MinSide / 720f, 0.62f, 1.4f);
        var gain = FoliaMath.Clamp01(beat.WaveGain);
        var hot = PendoloInk.Hot(pal);

        // Three meshing points: transmission/idler, idler/seconds, and the main wheel rim driving the transmission gear.
        var tx = _anchors.TransX + driftX;
        var ty = _anchors.TransY + driftY;
        var ix = _anchors.IdlerX + driftX;
        var iy = _anchors.IdlerY + driftY;
        var sx = _anchors.SecondX + driftX;
        var sy = _anchors.SecondY + driftY;

        (float X, float Y, float TX, float TY) Mesh(float ax, float ay, float bx, float by, float sign)
        {
            var mx = (ax + bx) * 0.5f;
            var my = (ay + by) * 0.5f;
            var dx = bx - ax;
            var dy = by - ay;
            var len = MathF.Max(0.001f, MathF.Sqrt(dx * dx + dy * dy));
            return (mx, my, -dy / len * sign, dx / len * sign);
        }

        Span<(float X, float Y, float TX, float TY)> meshes =
        [
            Mesh(tx, ty, ix, iy, 1f),
            Mesh(ix, iy, sx, sy, 1f),
            Mesh(hx, hy, tx, ty, 0f)
        ];
        // The third mesh sits on the main wheel's rim toward the transmission gear.
        var rimDx = tx - hx;
        var rimDy = ty - hy;
        var rimLen = MathF.Max(1f, MathF.Sqrt(rimDx * rimDx + rimDy * rimDy));
        meshes[2] = (hx + rimDx / rimLen * r * 1.0f, hy + rimDy / rimLen * r * 1.0f, -rimDy / rimLen, rimDx / rimLen);

        using var trail = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, BlendMode = SKBlendMode.Plus
        };
        using var head = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };

        for (var m = 0; m < meshes.Length; m++)
        {
            var mesh = meshes[m];
            for (var s = 0; s < 16; s++)
            {
                var key = _seed + m * 431 + s * 97 + 53;
                var dir = FoliaMath.Hash(key, 1) < 0.5f ? -1f : 1f;
                var speed = (195f + 335f * FoliaMath.Hash(key, 2)) * scale;
                var spread = (FoliaMath.Hash(key, 3) - 0.5f) * 0.95f;
                var life = 0.20f + 0.27f * FoliaMath.Hash(key, 4);
                if (age > life) continue;
                var vx = (mesh.TX * dir + mesh.TY * spread) * speed;
                var vy = (mesh.TY * dir - mesh.TX * spread) * speed;

                static float Drag(float a) => (1f - MathF.Exp(-2.7f * a)) / 2.7f;
                var prevAge = MathF.Max(0f, age - 0.036f);
                var d1 = Drag(age);
                var d0 = Drag(prevAge);
                var x1 = mesh.X + vx * d1;
                var y1 = mesh.Y + vy * d1 + 46f * age * age * scale;
                var x0 = mesh.X + vx * d0;
                var y0 = mesh.Y + vy * d0 + 46f * prevAge * prevAge * scale;
                var fade = MathF.Pow(MathF.Max(0f, 1f - age / life), 1.35f) * (0.42f + 0.58f * gain);
                var heat = FoliaMath.Hash(key, 5);
                var sparkColor = FoliaMath.Mix(pal.Gold, hot, 0.42f + 0.38f * heat);
                trail.StrokeWidth = MathF.Max(0.9f, 1.7f * scale * (0.55f + 0.6f * fade));
                trail.Color = PendoloDraw.Alpha(sparkColor, MathF.Min(1f, fade * 0.66f));
                canvas.DrawLine(x0, y0, x1, y1, trail);
                head.Color = PendoloDraw.Alpha(FoliaMath.Mix(hot, SKColors.White, 0.48f), MathF.Min(1f, fade * 1.18f));
                canvas.DrawCircle(x1, y1, MathF.Max(0.8f, 1.5f * scale * (0.5f + 0.6f * fade)), head);
            }
        }
    }
}
