using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Cadenza;

/// <summary>
/// Paints the Cadenza typography: per-word pop-in / spring settle, karaoke gold fill driven by the shared
/// LyricAnimationTiming envelope, layered bloom for the active word, a soft afterglow for passed words and the
/// golden halo ring that travels from word to word.
/// </summary>
internal static class CadenzaType
{
    private const int Waiting = 0;
    private const int Passed = 1;
    private const int Active = 2;

    private static int StatusOf(CadenzaUnit unit, float positionMs)
    {
        if (positionMs < unit.StartMs - 80d) return Waiting;
        return positionMs <= unit.EndMs ? Active : Passed;
    }

    private static float GlowEnvelope(CadenzaUnit unit, float positionMs, bool reduce)
    {
        if (reduce) return positionMs < unit.StartMs - 80d ? 0f : positionMs <= unit.EndMs ? .72f : .28f;
        var lead = FoliaMath.Smooth(FoliaMath.Clamp01((positionMs - (float)unit.StartMs + 180f) / 180f));
        var age = (positionMs - (float)unit.EndMs) / 1000f;
        var after = age <= 0f ? 1f : .28f + .72f * MathF.Exp(-age * 1.15f);
        return lead * after;
    }

    /// <summary>Soft radial halos behind the words; they bloom with the active word and breathe with bass / beat.</summary>
    public static void PaintHalos(SKCanvas canvas, in FoliaFrame frame, CadenzaLayout layout, float energy)
    {
        var t = frame.PositionMs;
        var reduce = frame.ReduceMotion;
        var exitFade = 1f - (reduce ? 0f : frame.Exit * .85f);
        var gold = FoliaMath.Mix(frame.Palette.Gold, frame.Palette.Warm, frame.Light ? .46f : .58f);
        var lightMul = frame.Light ? .42f : 1f;
        foreach (var unit in layout.Units)
        {
            var glow = GlowEnvelope(unit, t, reduce);
            if (glow <= .02f) continue;
            var active = t >= unit.StartMs - 110d && t <= unit.EndMs + 160d;
            var radius = MathF.Max(unit.Width * .62f, unit.Height) * (1.02f + energy * .16f + (active ? .12f : 0f));
            var alpha = glow * (frame.Light ? .090f : .195f) * (.82f + energy * .42f) * exitFade * lightMul;
            FoliaDraw.Radial(canvas, unit.CenterX, unit.CenterY - unit.Height * .05f, radius, gold, alpha, .78f);
        }
    }

    public static void PaintUnits(SKCanvas canvas, in FoliaFrame frame, CadenzaLayout layout, float energy)
    {
        if (layout.Units.Length == 0) return;
        var glyphs = layout.Line.Glyphs;
        var palette = frame.Palette;
        var t = frame.PositionMs;
        var time = (float)frame.Time;
        var reduce = frame.ReduceMotion;
        var size = layout.BaseSize;
        var lineStart = (float)layout.Line.StartMs;
        var exit = reduce ? 0f : frame.Exit;
        var exitSmooth = reduce ? 0f : FoliaMath.Smooth(frame.Exit);
        var energyClamped = FoliaMath.Clamp01(energy);
        var gold = FoliaMath.Mix(palette.Gold, palette.Warm, frame.Light ? .46f : .58f);
        var afterGold = FoliaMath.Mix(palette.Gold, palette.Warm, .30f);
        var hotColor = frame.Light ? FoliaMath.Lighten(gold, .10f) : FoliaMath.Lighten(gold, .24f);
        var ink = palette.Ink;

        for (var pass = 0; pass < 3; pass++)
        {
            foreach (var unit in layout.Units)
            {
                // waiting first, passed next, the word being sung on top.
                if (StatusOf(unit, t) != pass) continue;

                var enterStart = lineStart - 300f + unit.Order * 52f;
                var enterT = FoliaMath.Clamp01((t - enterStart) / 260f);
                var springT = FoliaMath.Clamp01((t - enterStart) / 480f);
                var enterAlpha = reduce ? 1f : FoliaMath.Smooth(enterT);
                var enterEase = FoliaMath.EaseOutCubic(FoliaMath.Clamp01((t - enterStart) / 420f));
                var enterScale = reduce ? 1f : .70f + .30f * FoliaMath.EaseOutBack(springT);

                var lead = reduce
                    ? (t >= unit.StartMs - 80d ? 1f : 0f)
                    : FoliaMath.Smooth(FoliaMath.Clamp01((t - (float)unit.StartMs + 180f) / 180f));
                var age = (t - (float)unit.StartMs) / 1000f;
                var kick = reduce || age < 0f ? 0f : MathF.Exp(-age * 6.2f) * MathF.Sin(MathF.Min(age, 1.2f) * 21f);
                var activeHold = reduce
                    ? (t >= unit.StartMs - 80d && t <= unit.EndMs + 180d ? 1f : 0f)
                    : lead * (1f - FoliaMath.Smooth(FoliaMath.Clamp01((t - (float)unit.EndMs) / 650f)));
                var grow = reduce
                    ? activeHold * .055f
                    : activeHold * (.105f + .022f * MathF.Sin(time * 8.6f + unit.Phase)) + energyClamped * .016f;
                var scale = unit.Scale * enterScale * (1f + grow + kick * .085f) * (1f + exit * .03f);
                var waitTilt = reduce ? 0f : (1f - lead) * 6.5f * unit.WaitRotSign;
                var floatRot = reduce ? 0f : MathF.Sin(time * .55f + unit.Phase) * 1.1f;
                var passProg = reduce ? 0f : FoliaMath.EaseInOutQuad(FoliaMath.Clamp01((t - (float)unit.EndMs) / 2600f));
                var rot = unit.Rotate + unit.EnterRot * (1f - enterEase) + waitTilt + floatRot + unit.PassedRotate * passProg +
                          kick * 3.4f * unit.WaitRotSign + unit.ExitRotate * exit;
                var floatX = reduce ? 0f : MathF.Sin(time * .62f + unit.Phase) * size * .020f * (1f + energyClamped * .6f);
                var floatY = reduce ? 0f : MathF.Cos(time * .77f + unit.Phase * 1.3f) * size * .026f * (1f + energyClamped * .5f);
                var x = unit.CenterX + unit.EnterDx * (1f - enterEase) + floatX + unit.DriftX * passProg + unit.ExitX * exit;
                var y = unit.CenterY + unit.EnterDy * (1f - enterEase) + floatY + unit.DriftY * passProg + unit.ExitY * exit;

                var alpha = enterAlpha * (1f - exitSmooth * .93f);
                if (alpha <= .012f) continue;
                var glowEnv = GlowEnvelope(unit, t, reduce);

                var origin = glyphs[unit.FirstGlyph].X;
                var mid = origin + unit.BaseWidth * .5f;
                var baseline0 = layout.Font.BaselineAt(0f) + (unit.IsCjk ? 0f : size * .035f);

                canvas.Save();
                canvas.Translate(x, y);
                canvas.RotateDegrees(rot);
                canvas.Scale(scale, scale);

                // 1) Layered bloom: wide aura, tight aura, crisp rim. Waiting words stay purely ink.
                if (glowEnv > .018f)
                {
                    var glowMul = frame.Light ? .46f : 1f;
                    var aWide = alpha * glowEnv * glowMul * (.54f + .18f * energyClamped);
                    var aMid = alpha * glowEnv * glowMul * (.48f + .12f * energyClamped);
                    using var wide = new SKPaint
                    {
                        IsAntialias = true, Color = FoliaMath.WithAlpha(gold, aWide),
                        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.3f, size * .30f))
                    };
                    using var midPaint = new SKPaint
                    {
                        IsAntialias = true, Color = FoliaMath.WithAlpha(gold, aMid),
                        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.2f, size * .115f))
                    };
                    for (var i = unit.FirstGlyph; i < unit.LastGlyph; i++)
                    {
                        var glyph = glyphs[i];
                        if (glyph.IsSpace) continue;
                        var lift = reduce ? 0f : FoliaLine.Sample(glyph, t).Lift * size * 1.12f;
                        var gx = glyph.X - mid;
                        var baseline = baseline0 - lift;
                        canvas.DrawText(glyph.Text, gx, baseline, glyph.Font, wide);
                        canvas.DrawText(glyph.Text, gx, baseline, glyph.Font, midPaint);
                    }

                    if (glowEnv > .25f)
                    {
                        using var rim = new SKPaint
                        {
                            IsAntialias = true, Color = FoliaMath.WithAlpha(FoliaMath.Lighten(gold, .10f), alpha * glowEnv * glowMul * .40f),
                            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.15f, size * .032f))
                        };
                        for (var i = unit.FirstGlyph; i < unit.LastGlyph; i++)
                        {
                            var glyph = glyphs[i];
                            if (glyph.IsSpace) continue;
                            var lift = reduce ? 0f : FoliaLine.Sample(glyph, t).Lift * size * 1.12f;
                            canvas.DrawText(glyph.Text, glyph.X - mid, baseline0 - lift, glyph.Font, rim);
                        }
                    }
                }

                // 2) Crisp glyphs: ink -> gold following the shared karaoke highlight, lifted by the shared envelope.
                var passedTint = FoliaMath.Clamp01((t - (float)unit.EndMs - 300f) / 1500f);
                using var crisp = new SKPaint { IsAntialias = true };
                for (var i = unit.FirstGlyph; i < unit.LastGlyph; i++)
                {
                    var glyph = glyphs[i];
                    if (glyph.IsSpace) continue;
                    var sample = FoliaLine.Sample(glyph, t);
                    var reach = FoliaMath.Smooth(FoliaMath.Clamp01(sample.Highlight + .05f));
                    // Once a glyph's syllable has begun, let the word's lead envelope warm it immediately so an
                    // active word reads as gold at its onset instead of lingering on ink.
                    if (glyph.Timing is { } timing && t >= (float)timing.StartTimeMs - 30f)
                        reach = MathF.Max(reach, .80f * lead);
                    var fill = FoliaMath.Mix(ink, gold, reach);
                    if (passedTint > .001f) fill = FoliaMath.Mix(fill, afterGold, passedTint * .45f * reach);
                    var activeGlyph = t >= unit.StartMs - 80d && t <= unit.EndMs + 260d;
                    var hot = FoliaMath.Clamp01((activeGlyph ? .55f : 0f) + sample.Glow * .70f);
                    if (hot > .001f) fill = FoliaMath.Mix(fill, hotColor, hot * .55f * reach * (frame.Light ? .55f : 1f));

                    var gx = glyph.X - mid;
                    var lift = reduce ? 0f : sample.Lift * size * 1.12f;
                    var baseline = baseline0 - lift;
                    var glyphScale = 1f + (reduce ? 0f : (sample.Scale - 1f) * 1.3f);
                    if (!reduce && sample.Glow > .025f)
                    {
                        using var glyphGlow = new SKPaint
                        {
                            IsAntialias = true,
                            Color = FoliaMath.WithAlpha(gold, alpha * sample.Glow * (frame.Light ? .22f : .50f)),
                            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.2f, size * .13f))
                        };
                        canvas.DrawText(glyph.Text, gx, baseline, glyph.Font, glyphGlow);
                    }

                    crisp.Color = FoliaMath.WithAlpha(fill, alpha * (.88f + .12f * reach));
                    if (MathF.Abs(glyphScale - 1f) > .002f)
                    {
                        var cx = gx + glyph.Advance * .5f;
                        canvas.Save();
                        canvas.Translate(cx, baseline);
                        canvas.Scale(glyphScale, glyphScale);
                        canvas.Translate(-cx, -baseline);
                        canvas.DrawText(glyph.Text, gx, baseline, glyph.Font, crisp);
                        canvas.Restore();
                    }
                    else
                    {
                        canvas.DrawText(glyph.Text, gx, baseline, glyph.Font, crisp);
                    }
                }

                canvas.Restore();
            }
        }
    }

    /// <summary>The gold halo ring: thin stroked circle, soft radial fill, rotating bright arc and an onset ripple.</summary>
    public static void PaintRing(SKCanvas canvas, in FoliaFrame frame, CadenzaLayout layout, float energy)
    {
        var timeline = layout.Timeline;
        if (timeline.Length == 0) return;
        var t = frame.PositionMs;
        var reduce = frame.ReduceMotion;
        var time = (float)frame.Time;
        var exit = reduce ? 0f : frame.Exit;
        var palette = frame.Palette;
        var size = layout.BaseSize;

        var current = -1;
        for (var k = 0; k < timeline.Length; k++)
        {
            if ((float)timeline[k].StartMs <= t) current = k;
            else break;
        }

        float fromX, fromY, fromR, toX = 0f, toY = 0f, toR = 0f, blend = 0f, appear, fadeOut = 1f;
        if (current < 0)
        {
            var first = timeline[0];
            fromX = first.RingX;
            fromY = first.RingY;
            fromR = first.RingR;
            appear = reduce ? 0f : FoliaMath.Smooth(FoliaMath.Clamp01((t - ((float)first.StartMs - 420f)) / 360f));
        }
        else
        {
            var cur = timeline[current];
            fromX = cur.RingX;
            fromY = cur.RingY;
            fromR = cur.RingR;
            appear = 1f;
            if (reduce)
            {
                fadeOut = 1f;
                if (t > cur.EndMs)
                {
                    var age = (float)((t - cur.EndMs) / 1000d);
                    fadeOut = FoliaMath.Lerp(1f, .42f, FoliaMath.Smooth(FoliaMath.Clamp01(age / 1.4f)));
                }
            }
            else if (current + 1 < timeline.Length)
            {
                var next = timeline[current + 1];
                var windowStart = (float)next.StartMs - 170f;
                var windowEnd = (float)next.StartMs - 12f;
                blend = FoliaMath.Smooth(FoliaMath.Clamp01((t - windowStart) / MathF.Max(1f, windowEnd - windowStart)));
                toX = next.RingX;
                toY = next.RingY;
                toR = next.RingR;
            }
            else
            {
                var age = (t - (float)cur.EndMs) / 1000f;
                fadeOut = age <= 0f ? 1f : FoliaMath.Lerp(1f, .36f, FoliaMath.Smooth(FoliaMath.Clamp01(age / 1.3f)));
            }
        }

        if (appear <= .01f) return;
        var arc = MathF.Sin(MathF.PI * blend);
        var ringX = blend > 0f ? FoliaMath.Lerp(fromX, toX, blend) : fromX;
        var ringY = (blend > 0f ? FoliaMath.Lerp(fromY, toY, blend) : fromY) - (reduce ? 0f : arc * size * .22f);
        var ringR = blend > 0f ? FoliaMath.Lerp(fromR, toR, blend) * (1f - .10f * arc) : fromR;
        var pulse = reduce ? 0f : energy;
        ringR *= 1f + pulse * .045f;
        var alpha = appear * fadeOut * (1f - exit * .86f);
        if (alpha <= .01f) return;

        var gold = FoliaMath.Mix(palette.Gold, palette.Warm, frame.Light ? .46f : .58f);
        var lightHot = FoliaMath.Lighten(gold, .34f);

        // Soft radial fill under the ring, breathing with the bass.
        FoliaDraw.Radial(canvas, ringX, ringY, ringR * 1.38f, gold, alpha * (frame.Light ? .085f : .19f) * (.82f + .5f * pulse));
        if (!reduce && pulse > .02f)
            FoliaDraw.Radial(canvas, ringX, ringY, ringR * 1.9f, gold, alpha * .06f * pulse);

        var strokeWidth = MathF.Max(1.25f, size * .016f);
        using (var glowStroke = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeWidth * 2.4f,
                   Color = FoliaMath.WithAlpha(gold, alpha * (frame.Light ? .22f : .42f)),
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(2f, size * .045f))
               })
            canvas.DrawCircle(ringX, ringY, ringR, glowStroke);
        using (var stroke = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeWidth,
                   Color = FoliaMath.WithAlpha(FoliaMath.Mix(gold, lightHot, .35f), alpha * (frame.Light ? .74f : .88f))
               })
            canvas.DrawCircle(ringX, ringY, ringR, stroke);

        // A brighter arc and bead orbit the ring so it reads as alive without becoming a spinner.
        var order = current >= 0 ? timeline[current].Order : timeline[0].Order;
        var angle0 = reduce ? 36f + order * 47f : time * 46f + order * 53f;
        var sweep = reduce ? 104f : 92f;
        using (var path = new SKPath())
        {
            path.AddArc(new SKRect(ringX - ringR, ringY - ringR, ringX + ringR, ringY + ringR), angle0, sweep);
            using var arcPaint = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeWidth * 1.5f, StrokeCap = SKStrokeCap.Round,
                Color = FoliaMath.WithAlpha(FoliaMath.Lighten(gold, .32f), alpha * (frame.Light ? .72f : .95f))
            };
            canvas.DrawPath(path, arcPaint);
        }

        var aEnd = (angle0 + sweep) * MathF.PI / 180f;
        FoliaDraw.SoftDot(canvas, ringX + MathF.Cos(aEnd) * ringR, ringY + MathF.Sin(aEnd) * ringR, strokeWidth * 1.35f,
            FoliaMath.Lighten(gold, .42f), alpha * .9f);

        // Onset ripple: one thin outward ring per word.
        if (!reduce && current >= 0)
        {
            var age = (t - (float)timeline[current].StartMs) / 1000f;
            if (age >= 0f && age < .95f)
            {
                var p = FoliaMath.EaseOutCubic(age / .95f);
                var rr = ringR * (1.02f + .44f * p);
                using var ripple = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(1f, strokeWidth * .72f),
                    Color = FoliaMath.WithAlpha(gold, (1f - p) * (1f - p) * .34f * alpha * (frame.Light ? .7f : 1f))
                };
                canvas.DrawCircle(ringX, ringY, rr, ripple);
            }
        }
    }
}
