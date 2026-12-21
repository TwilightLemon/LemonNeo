using Avalonia;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 云阶 / Partita painted work. The line becomes a staggered staircase of serif rows; every row enters on its own
/// beat with a guide rule and an anchor tick, the rule draws in from its tick and warms to gold while the row is
/// being sung, and the current syllable blooms amber while finished ones settle back into soft white.
/// </summary>
internal sealed class PartitaArt : FoliaArt
{
    private readonly PartitaLayout _layout;
    private readonly int _index;
    private readonly int _seed;
    private readonly SKPath _triangle;
    private readonly SKPath _cross;
    private readonly SKPath _quad;
    private readonly SKPath _star;
    private readonly SKPath _squiggle;

    public Rect Hit { get; }

    public PartitaArt(in FoliaFrame frame)
    {
        _layout = PartitaLayout.Build(in frame);
        _index = frame.Index;
        _seed = unchecked(frame.Seed * 131 + frame.Index * 7919 + 17);
        Hit = _layout.Hit;
        _triangle = BuildTriangle();
        _cross = BuildCross();
        _quad = BuildQuad();
        _star = BuildStar();
        _squiggle = BuildSquiggle();
    }

    public void RegisterTargets(List<(Rect Area, int Index)> targets) => targets.Add((Hit, _index));

    public override void Dispose()
    {
        // FoliaText.Dispose is a lifetime-safe no-op; the cached SKPaths stay alive for queued compositor frames
        // and are reclaimed by GC finalizers once no recorded draw operation references this art anymore.
        _layout.Dispose();
    }

    private readonly record struct GlyphState(float Heat, float Glow, float Lift);

    private readonly record struct RowPose(float Reveal, float Exit, float Ease, float Dx, float Dy, float Rot, float Scale,
        float Alpha, float GuideAlpha, float LineE, float Heat, float Passed);

    public override void Paint(SKCanvas canvas, in FoliaFrame frame)
    {
        var w = frame.W;
        var h = frame.H;
        var palette = frame.Palette;
        var reduce = frame.ReduceMotion;
        var motion = reduce ? 0f : 1f;
        var time = (float)frame.Time;
        var pos = frame.PositionMs;
        var audio = frame.Audio;
        var hasSignal = audio.HasSignal;
        var bass = hasSignal ? FoliaMath.Clamp01(audio.Bass) : 0f;
        var beat = hasSignal ? FoliaMath.Clamp01(audio.Beat) : 0f;
        var energy = hasSignal
            ? FoliaMath.Clamp01(bass * .52f + beat * .30f + FoliaMath.Clamp01(audio.Level) * .18f)
            : FoliaMath.Clamp01(audio.WordPulse * .62f);
        var artwork = !frame.Source.ArtworkData.IsEmpty;
        var rows = _layout.Rows;
        var em = _layout.BaseSize;

        var ink = FoliaMath.Mix(palette.Ink, palette.InkSoft, .20f);
        var gold = ResolveGold(palette);
        var goldHot = FoliaMath.Mix(gold, SKColors.White, frame.Light ? .08f : .18f);
        var bloom = FoliaMath.Mix(gold, palette.Warm, .30f);

        // Shared stage atmosphere: themed veil, drifting light pools, orbits, dust and vignette.
        FoliaDecor.Paint(canvas, frame, 1.04f, variant: 2, veil: artwork ? .52f : .43f, shapes: false);

        // Composed geometric score marks placed around the staircase rather than scattered.
        if (rows.Count > 0) PaintMarks(canvas, frame, ink, gold, bloom, bass, beat, energy, motion, time);

        // A quiet pool behind the lyric block keeps the stepped typography readable over mesh / artwork.
        if (rows.Count > 0)
        {
            var blockH = MathF.Max(1f, _layout.BlockBottom - _layout.BlockTop);
            FoliaDecor.TextBackdrop(canvas, frame, _layout.BlockCenterX, _layout.BlockCenterY + em * .02f,
                MathF.Max(w * .26f, _layout.ColumnSpan * .62f), MathF.Max(h * .33f, blockH * .72f),
                frame.Light ? .30f : artwork ? .56f : .44f);
            Bloom(canvas, _layout.BlockCenterX, _layout.BlockCenterY + em * .04f,
                MathF.Max(w * .30f, _layout.ColumnSpan * .72f), bloom,
                (frame.Light ? .035f : .055f) + energy * (frame.Light ? .025f : .055f), .90f, !frame.Light);
        }

        PaintGhost(canvas, frame, ink, bass, beat, motion, time);

        if (rows.Count > 0)
        {
            // Subtle camera sway / bass breathing around the whole staircase.
            var swayX = motion * (MathF.Sin(time * .27f) * .0048f + MathF.Sin(time * .17f + 1.3f) * .0024f) * w;
            var swayY = motion * (MathF.Cos(time * .23f + .4f) * .0038f + MathF.Sin(time * .13f) * .002f) * h;
            var camRot = motion * MathF.Sin(time * .19f + .7f) * .34f;
            var camScale = 1f + motion * (bass * .007f + beat * .005f);

            canvas.Save();
            canvas.Translate(_layout.BlockCenterX, _layout.BlockCenterY);
            canvas.RotateDegrees(camRot);
            canvas.Scale(camScale, camScale);
            canvas.Translate(-_layout.BlockCenterX, -_layout.BlockCenterY);

            var poses = new RowPose[rows.Count];
            for (var i = 0; i < rows.Count; i++)
                poses[i] = ComputePose(rows[i], rows.Count, in frame, time, motion, bass, beat, energy, swayX, swayY);

            for (var i = 0; i < rows.Count; i++)
                PaintGuide(canvas, rows[i], poses[i], in frame, ink, gold, goldHot, motion, beat);

            for (var i = 0; i < rows.Count; i++)
                PaintRowLight(canvas, rows[i], poses[i], in frame, gold, goldHot, bloom, energy, motion, time);

            for (var i = 0; i < rows.Count; i++)
                PaintRowGlyphs(canvas, rows[i], poses[i], in frame, ink, gold, goldHot, motion, time);

            canvas.Restore();
        }

        PaintAux(canvas, frame, ink, palette.Accent, palette.Shade);
    }

    private static SKColor ResolveGold(FoliaPalette palette)
    {
        var (h, s, l) = FoliaMath.ToHsl(palette.Gold);
        var sat = FoliaMath.Clamp(s + .14f, .55f, .86f);
        var light = palette.Light
            ? FoliaMath.Clamp(l - .03f, .28f, .46f)
            : FoliaMath.Clamp(l - .075f, .60f, .76f);
        return FoliaMath.FromHsl(h - 4f, sat, light);
    }

    private static void Bloom(SKCanvas canvas, float cx, float cy, float radius, SKColor color, float alpha,
        float squashY, bool additive)
    {
        if (alpha <= .002f || radius <= .5f) return;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            BlendMode = additive ? SKBlendMode.Plus : SKBlendMode.SrcOver
        };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), radius,
            [FoliaMath.WithAlpha(color, alpha), FoliaMath.WithAlpha(color, alpha * .48f), FoliaMath.WithAlpha(color, 0)],
            [0, .42f, 1], SKShaderTileMode.Clamp);
        canvas.Save();
        canvas.Translate(cx, cy);
        if (MathF.Abs(squashY - 1f) > .001f) canvas.Scale(1f, squashY);
        canvas.DrawCircle(0, 0, radius, paint);
        canvas.Restore();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Background marks
    // ------------------------------------------------------------------------------------------------------------

    private void PaintMarks(SKCanvas canvas, in FoliaFrame frame, SKColor ink, SKColor gold, SKColor bloom, float bass,
        float beat, float energy, float motion, float time)
    {
        var w = frame.W;
        var h = frame.H;
        var palette = frame.Palette;
        var em = _layout.BaseSize;
        var rows = _layout.Rows;
        var left = float.MaxValue;
        var right = float.MinValue;
        foreach (var row in rows)
        {
            left = MathF.Min(left, row.GuideX0);
            right = MathF.Max(right, row.GuideX1);
        }

        var top = _layout.BlockTop;
        var bottom = _layout.BlockBottom;
        var blockH = MathF.Max(1f, bottom - top);
        var cool = FoliaMath.Mix(palette.Mint, palette.Sky, .35f);
        var art = !frame.Source.ArtworkData.IsEmpty;
        var boost = frame.Light ? .85f : art ? 1.08f : 1f;
        var pulse = 1f + motion * (bass * .055f + beat * .035f);
        var hero = rows[0];
        foreach (var row in rows)
            if (row.Hero)
            {
                hero = row;
                break;
            }
        var heroHeat = RowHeat(in hero, frame.PositionMs);

        float PlaceX(float x) => Math.Clamp(x, em * .35f, w - em * .35f);
        float PlaceY(float y) => Math.Clamp(y, em * .35f, h - em * .35f);

        // Big translucent triangle tucked behind the first row.
        Mark(canvas, _triangle, PlaceX(left - em * .55f), PlaceY(top + em * .40f), em * 1.34f * pulse,
            -24f + motion * MathF.Sin(time * .21f) * 5f, cool, .115f * boost, .15f * boost, 1.05f, motion, time);

        // Filled cross, upper right.
        Mark(canvas, _cross, PlaceX(right + em * 2.15f), PlaceY(h * .135f), em * .68f * pulse,
            -14f + motion * (time * 3.6f + MathF.Sin(time * .17f) * 8f), cool, .19f * boost, .24f * boost, 1.05f, motion, time);

        // Large translucent quad bleeding off the right edge.
        Mark(canvas, _quad, PlaceX(right + em * 3.05f), PlaceY(h * .27f), em * 1.46f,
            28f + motion * time * 2.1f, cool, .075f * boost, .10f * boost, 1.0f, motion, time);

        // Outlined square drifting on the left.
        Mark(canvas, _quad, PlaceX(left - em * 2.25f), PlaceY(h * .315f), em * 1.02f,
            -16f + motion * MathF.Sin(time * .19f + 1.4f) * 7f, ink, .018f * boost, .105f * boost, 1.0f, motion, time);

        // Small bright triangle pointing at the hero row, the visual "play" marker of the staircase.
        var heroX = hero.TickLeft ? hero.GuideX0 - em * .62f : hero.GuideX1 + em * .62f;
        var heroY = hero.CenterY - em * .24f;
        Mark(canvas, _triangle, PlaceX(heroX), PlaceY(heroY), em * (.46f + .10f * heroHeat) * (1f + motion * beat * .10f),
            14f + motion * MathF.Sin(time * .43f) * 6f, FoliaMath.Mix(cool, gold, .22f + heroHeat * .45f),
            (.24f + heroHeat * .14f) * boost, (.30f + heroHeat * .18f) * boost, 1.05f, motion, time);

        // Outlined quad lower-left.
        Mark(canvas, _quad, PlaceX(left - em * 1.05f), PlaceY(bottom + em * .15f), em * 1.12f,
            -26f + motion * MathF.Sin(time * .23f + 2.2f) * 6f, ink, .018f * boost, .10f * boost, 1.0f, motion, time);

        // Ring with a bead circling it, left of the staircase.
        var ringX = PlaceX(left - em * 3.15f);
        var ringY = PlaceY(h * .57f);
        var ringR = em * .74f;
        var ringTint = FoliaMath.Mix(ink, palette.Accent, .2f);
        using (var ring = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.05f,
                   Color = FoliaMath.WithAlpha(ringTint, .13f * boost)
               })
        {
            canvas.DrawCircle(ringX, ringY, ringR, ring);
        }

        using (var ring = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = .9f,
                   Color = FoliaMath.WithAlpha(ringTint, .07f * boost)
               })
        {
            canvas.DrawCircle(ringX, ringY, ringR * .62f, ring);
        }

        if (motion > 0f)
        {
            var angle = time * .42f + 1.1f;
            var bx = ringX + MathF.Cos(angle) * ringR;
            var by = ringY + MathF.Sin(angle) * ringR;
            using var bead = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(gold, (.50f + bass * .25f) * boost) };
            canvas.DrawCircle(bx, by, MathF.Max(1.6f, em * .022f), bead);
        }

        // Faint squiggle on the right, below the quad.
        Mark(canvas, _squiggle, PlaceX(right + em * 2.35f), PlaceY(bottom - em * .30f), em * .92f,
            motion * MathF.Sin(time * .26f + .8f) * 7f, ink, 0f, .12f * boost, 1.25f, motion, time);

        // Filled triangle bottom-right and a star sparkle bottom-left.
        Mark(canvas, _triangle, PlaceX(right + em * 1.75f), PlaceY(bottom + em * .38f), em * .48f * pulse,
            12f + motion * MathF.Sin(time * .33f) * 8f, cool, .17f * boost, .20f * boost, 1.0f, motion, time);
        var twinkle = motion > 0f ? .62f + .38f * FoliaMath.Sin01(time * 1.25f + .8f) : .8f;
        Mark(canvas, _star, PlaceX(left + em * .35f), PlaceY(bottom + em * .58f), em * (.26f + .05f * twinkle),
            motion * time * 5f, FoliaMath.Mix(ink, gold, .35f), 0f, (.17f * twinkle + beat * .12f) * boost, 1.0f, motion,
            time);

        // A soft breathing halo of the theme accent low on the stage.
        if (energy > .01f)
            Bloom(canvas, w * .5f, h * .90f, w * .34f, bloom, (frame.Light ? .025f : .05f) * energy, .42f, !frame.Light);
    }

    private static void Mark(SKCanvas canvas, SKPath path, float x, float y, float size, float rotation, SKColor tint,
        float fillAlpha, float strokeAlpha, float strokeWidth, float motion, float time)
    {
        if (fillAlpha <= .001f && strokeAlpha <= .001f) return;
        var breathe = 1f + motion * .028f * MathF.Sin(time * .74f + x * .013f + y * .011f);
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(rotation);
        canvas.Scale(size * breathe, size * breathe);
        if (fillAlpha > .001f)
        {
            using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(tint, fillAlpha) };
            canvas.DrawPath(path, fill);
        }

        if (strokeAlpha > .001f)
        {
            using var stroke = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeWidth / MathF.Max(1f, size * breathe),
                StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(tint, strokeAlpha)
            };
            canvas.DrawPath(path, stroke);
        }

        canvas.Restore();
    }

    private static SKPath BuildTriangle()
    {
        var path = new SKPath();
        path.MoveTo(-.86f, .70f);
        path.LineTo(.92f, .22f);
        path.LineTo(-.18f, -.82f);
        path.Close();
        return path;
    }

    private static SKPath BuildCross()
    {
        var path = new SKPath();
        path.AddRect(new SKRect(-.34f, -1f, .34f, 1f));
        path.AddRect(new SKRect(-1f, -.34f, 1f, .34f));
        return path;
    }

    private static SKPath BuildQuad()
    {
        var path = new SKPath();
        path.MoveTo(-.9f, -.62f);
        path.LineTo(.72f, -.86f);
        path.LineTo(.94f, .66f);
        path.LineTo(-.70f, .9f);
        path.Close();
        return path;
    }

    private static SKPath BuildStar()
    {
        var path = new SKPath();
        for (var i = 0; i < 8; i++)
        {
            var radius = i % 2 == 0 ? 1f : .34f;
            var angle = i * MathF.PI / 4f - MathF.PI / 2f;
            var x = MathF.Cos(angle) * radius;
            var y = MathF.Sin(angle) * radius;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        path.Close();
        return path;
    }

    private static SKPath BuildSquiggle()
    {
        var path = new SKPath();
        path.MoveTo(-1f, .35f);
        path.CubicTo(-.55f, -1.1f, -.12f, 1.0f, .22f, 0f);
        path.CubicTo(.48f, -.72f, .85f, -.25f, 1f, -.5f);
        return path;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Ghost echo
    // ------------------------------------------------------------------------------------------------------------

    private void PaintGhost(SKCanvas canvas, in FoliaFrame frame, SKColor ink, float bass, float beat, float motion,
        float time)
    {
        var ghostFont = _layout.GhostFont;
        var glyphs = _layout.GhostGlyphs;
        if (ghostFont is null || glyphs.Length == 0) return;
        var w = frame.W;
        var h = frame.H;
        var enter = FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.ElapsedMs + 80d) / 950d)));
        var exit = FoliaMath.Smooth(FoliaMath.Clamp01(frame.Exit));
        var alpha = (frame.Light ? .075f : .11f) * enter * (1f - exit * .7f);
        if (alpha <= .002f) return;
        var size = _layout.GhostSize;
        var tint = FoliaMath.Mix(ink, frame.Palette.Accent, .55f);
        var driftX = motion * (MathF.Sin(time * .11f + 1.2f) * w * .028f + MathF.Sin(time * .053f) * w * .012f);
        var driftY = motion * MathF.Cos(time * .09f + .6f) * h * .014f;
        var cx = w * .5f + driftX;
        var cy = h * .412f + driftY;
        var rot = -2.4f + motion * (MathF.Sin(time * .07f + .4f) * .55f) + (1f - enter) * 1.8f;
        var scale = .965f + .035f * enter + (motion > 0f ? bass * .014f + beat * .006f : 0f);
        var left = -_layout.GhostWidth * .5f;
        var baseline = ghostFont.BaselineAt(0f);

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(rot);
        canvas.Scale(scale, scale);

        using (var outline = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
                   StrokeWidth = MathF.Max(1f, size * .0085f), Color = FoliaMath.WithAlpha(tint, alpha * 1.2f)
               })
        {
            foreach (var glyph in glyphs)
                if (!glyph.IsSpace)
                    canvas.DrawText(glyph.Text, left + glyph.X, baseline, glyph.Font, outline);
        }

        using (var fill = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(tint, alpha * .42f) })
        {
            foreach (var glyph in glyphs)
                if (!glyph.IsSpace)
                    canvas.DrawText(glyph.Text, left + glyph.X, baseline, glyph.Font, fill);
        }

        canvas.Restore();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Row poses / guide rules
    // ------------------------------------------------------------------------------------------------------------

    private static RowPose ComputePose(in PartitaRow row, int rowCount, in FoliaFrame frame, float time, float motion,
        float bass, float beat, float energy, float swayX, float swayY)
    {
        var pos = frame.PositionMs;
        var reduce = frame.ReduceMotion;
        var exit = FoliaMath.Clamp01(frame.Exit);
        var revealT = reduce ? 1f : FoliaMath.Clamp01((float)((pos - row.RevealStartMs) / 640d));
        var ease = FoliaMath.EaseOutCubic(revealT);
        var exitDelay = (rowCount - 1 - row.Index) * .04f;
        var exitLocal = reduce ? exit : FoliaMath.Clamp01((exit - exitDelay) / MathF.Max(.25f, 1f - exitDelay));
        var sign = row.TickLeft ? -1f : 1f;
        var sway = motion * (MathF.Sin(time * .61f + row.Phase) * .026f + energy * .012f) * row.Em;
        var dx = motion * ((1f - ease) * sign * row.Em * .86f + exitLocal * sign * row.Em * .20f) + motion * swayX;
        var dy = motion * ((1f - ease) * row.Em * .44f - exitLocal * row.Em * .24f) + motion * swayY + sway;
        var rot = motion * ((1f - ease) * sign * 3.0f + MathF.Sin(time * .53f + row.Phase * 1.3f) * .46f +
                            exitLocal * sign * 1.5f);
        var scale = row.RowScale * FoliaMath.Lerp(.87f, 1f, ease) * (1f + motion * (bass * .009f + beat * .006f));
        var alpha = (reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01(revealT * 1.7f))) * (1f - FoliaMath.Smooth(exitLocal));
        var guideAlpha = (reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - row.RevealStartMs) / 420d)))) *
                         (1f - FoliaMath.Smooth(exitLocal));
        var lineE = reduce ? 1f : FoliaMath.EaseOutCubic(FoliaMath.Clamp01((float)((pos - row.RevealStartMs - 80d) / 540d)));
        var heat = RowHeat(in row, pos);
        var passed = pos > row.LastEndMs ? FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - row.LastEndMs) / 420d))) : 0f;
        return new RowPose(revealT, exitLocal, ease, dx, dy, rot, scale, alpha, guideAlpha, lineE, heat, passed);
    }

    private static float RowHeat(in PartitaRow row, double pos)
    {
        if (pos < row.FirstStartMs) return 0f;
        if (pos <= row.LastEndMs)
            return FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - (row.FirstStartMs - 120d)) / 240d)));
        return MathF.Exp(-(float)(pos - row.LastEndMs) / 540f);
    }

    private static void PaintGuide(SKCanvas canvas, in PartitaRow row, in RowPose pose, in FoliaFrame frame, SKColor ink,
        SKColor gold, SKColor goldHot, float motion, float beat)
    {
        if (pose.GuideAlpha <= .004f) return;
        var y = row.LineY;
        var baseTint = FoliaMath.Mix(ink, frame.Palette.Accent, .16f);
        var lw = MathF.Max(1.0f, row.Em * .013f);
        var tickW = MathF.Max(1.5f, row.Em * .021f);
        var tickT = motion > 0f
            ? FoliaMath.EaseOutCubic(FoliaMath.Clamp01((float)((frame.PositionMs - (row.RevealStartMs + 60d)) / 380d)))
            : 1f;
        var tickH = row.Em * .40f * tickT * (1f + motion * pose.Heat * beat * .22f);
        var lightMul = frame.Light ? 1.12f : 1f;

        // The rule grows out of its anchor side as the row enters.
        float x0, x1;
        if (row.TickLeft)
        {
            x0 = row.GuideX0;
            x1 = FoliaMath.Lerp(row.GuideX0, row.GuideX1, pose.LineE);
        }
        else
        {
            x0 = FoliaMath.Lerp(row.GuideX1, row.GuideX0, pose.LineE);
            x1 = row.GuideX1;
        }

        if (x1 - x0 > .8f)
        {
            var baseA = (.17f + .12f * pose.Passed) * pose.GuideAlpha * lightMul;
            FoliaDraw.Line(canvas, x0, y, x1, y, baseTint, lw, baseA);
            if (pose.Heat > .015f)
            {
                FoliaDraw.GlowLine(canvas, x0, y, x1, y, gold, lw * 1.2f, .52f * pose.Heat * pose.GuideAlpha);
                FoliaDraw.Line(canvas, x0, y, x1, y, goldHot, lw, .86f * pose.Heat * pose.GuideAlpha);
            }
        }

        if (tickH > .5f)
        {
            var tx = row.TickX;
            var ty0 = y - tickH;
            var ty1 = y + tickW * .7f;
            var tickTint = FoliaMath.Mix(FoliaMath.Mix(baseTint, ink, .25f), gold, pose.Heat);
            var tickA = (.46f + .24f * pose.Passed + .34f * pose.Heat) * pose.GuideAlpha * lightMul;
            if (pose.Heat > .02f)
                FoliaDraw.GlowLine(canvas, tx, ty0, tx, ty1, gold, tickW * 1.35f, .58f * pose.Heat * pose.GuideAlpha);
            FoliaDraw.Line(canvas, tx, ty0, tx, ty1, tickTint, tickW, MathF.Min(1f, tickA));
        }

        // A small glowing bead runs along the active rule like a playhead across a measure line.
        var bead = pose.Heat * pose.GuideAlpha;
        if (bead > .03f && row.GuideX1 - row.GuideX0 > 6f)
        {
            var span = (float)Math.Clamp((frame.PositionMs - row.FirstStartMs) / Math.Max(1d, row.LastEndMs - row.FirstStartMs),
                0d, 1d);
            var bx = FoliaMath.Lerp(row.GuideX0 + row.Em * .26f, row.GuideX1 - row.Em * .26f, span);
            var br = MathF.Max(1.5f, row.Em * .020f) *
                     (1f + bead * .25f + (frame.ReduceMotion ? 0f : beat * .4f * bead));
            FoliaDraw.Radial(canvas, bx, y, br * 7.5f, gold, .30f * bead, .72f);
            FoliaDraw.SoftDot(canvas, bx, y, br, goldHot, bead);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Light pass: bloom, glyph halos, drifting motes
    // ------------------------------------------------------------------------------------------------------------

    private void PaintRowLight(SKCanvas canvas, in PartitaRow row, in RowPose pose, in FoliaFrame frame, SKColor gold,
        SKColor goldHot, SKColor bloom, float energy, float motion, float time)
    {
        if (pose.Alpha <= .004f) return;
        var glyphs = _layout.Line.Glyphs;
        var font = _layout.Font;
        var pos = frame.PositionMs;
        var size = font.Size;
        var localBaseline = font.BaselineAt(0f);
        var origin = glyphs[row.FirstGlyph].X + row.RawWidth * .5f;
        var exitBlur = frame.ReduceMotion ? 0f : pose.Exit;
        var weight = 0f;
        var wcx = 0f;
        var wcy = 0f;

        canvas.Save();
        canvas.Translate(row.CenterX + pose.Dx, row.CenterY + pose.Dy);
        canvas.RotateDegrees(pose.Rot);
        canvas.Scale(pose.Scale, pose.Scale);

        // Soft ambient bloom under every glowing glyph first.
        for (var g = row.FirstGlyph; g < row.LastGlyph; g++)
        {
            var glyph = glyphs[g];
            if (glyph.IsSpace) continue;
            var state = SampleGlyph(pos, in glyph, _layout.Line);
            if (state.Glow <= .015f) continue;
            var gx = glyph.X - origin;
            var cx = gx + glyph.Advance * .5f;
            var cy = -size * .03f - state.Lift * size * .055f;
            var wgt = MathF.Pow(state.Glow, 1.6f) * (glyph.IsCjk ? 1f : 1.35f);
            weight += wgt;
            wcx += cx * wgt;
            wcy += cy * wgt;
            var radius = size * (1.25f + .95f * state.Glow);
            Bloom(canvas, cx, cy, radius, bloom,
                (frame.Light ? .13f : .20f) * MathF.Pow(state.Glow, 1.35f) * pose.Alpha * (1f + energy * .4f), .86f,
                !frame.Light);
        }

        if (weight > .02f)
        {
            var wcxn = wcx / weight;
            var wcyn = wcy / weight;
            var spread = MathF.Min(1f, weight);
            var radius = size * (2.55f + .65f * spread + motion * .30f * (energy + .15f));
            Bloom(canvas, wcxn, wcyn, radius, bloom,
                (frame.Light ? .16f : .27f) * MathF.Min(1f, weight) * pose.Alpha * (1f + energy * .45f), .84f,
                !frame.Light);
            if (motion > 0f)
                PaintMotes(canvas, wcxn, wcyn, MathF.Min(1f, weight), row, pose.Alpha, in frame, gold, goldHot, time);
        }

        // Blurred glyph halos (outer halo, inner heat, and a soft dissolve while the row exits).
        using var halo = new SKPaint { IsAntialias = true };
        for (var g = row.FirstGlyph; g < row.LastGlyph; g++)
        {
            var glyph = glyphs[g];
            if (glyph.IsSpace) continue;
            var state = SampleGlyph(pos, in glyph, _layout.Line);
            if (state.Glow <= .012f && state.Heat <= .012f && exitBlur <= .02f) continue;
            var ord = _layout.UnitOrdinal[g];
            if (ord < 0) ord = 0;
            var revealT = frame.ReduceMotion ? 1f : FoliaMath.Clamp01((float)((pos - (row.RevealStartMs + ord * 42d)) / 640d));
            var eG = frame.ReduceMotion ? 1f : FoliaMath.EaseOutCubic(revealT);
            var glyphAlpha = frame.ReduceMotion ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01(revealT * 1.65f));
            if (glyphAlpha <= .004f) continue;
            var sign = row.TickLeft ? -1f : 1f;
            var gx = glyph.X - origin + (1f - eG) * sign * size * .22f;
            var by = localBaseline - state.Lift * size * .055f + (1f - eG) * size * .26f;
            var popMax = (_layout.UnitSize[g] <= 1 ? .155f : .105f) * (row.Hero ? 1.04f : 1f);
            var pop = 1f + popMax * state.Lift;
            var cx = gx + glyph.Advance * .5f;
            var cy = localBaseline - size * .34f - state.Lift * size * .055f + (1f - eG) * size * .26f;
            var transformed = MathF.Abs(pop - 1f) > .002f;
            canvas.Save();
            if (transformed)
            {
                canvas.Translate(cx, cy);
                canvas.Scale(pop, pop);
                canvas.Translate(-cx, -cy);
            }

            var a = glyphAlpha * pose.Alpha;
            if (state.Glow > .012f)
            {
                DrawBlurredText(canvas, glyph, gx, by, halo, bloom,
                    (frame.Light ? .38f : .56f) * state.Glow * a * (.82f + energy * .35f),
                    size * (.15f + .07f * state.Glow));
                DrawBlurredText(canvas, glyph, gx, by, halo, goldHot, (frame.Light ? .42f : .62f) * state.Glow * a,
                    size * .052f);
            }
            else if (state.Heat > .012f)
            {
                DrawBlurredText(canvas, glyph, gx, by, halo, goldHot, .30f * state.Heat * a, size * .032f);
            }

            if (exitBlur > .02f)
            {
                var tint = FoliaMath.Mix(FoliaMath.Mix(frame.Palette.Ink, goldHot, state.Heat), goldHot, .45f);
                DrawBlurredText(canvas, glyph, gx, by, halo, tint, .55f * exitBlur * a, size * .12f * exitBlur);
            }

            canvas.Restore();
        }

        canvas.Restore();
    }

    private static void DrawBlurredText(SKCanvas canvas, in FoliaGlyph glyph, float x, float y, SKPaint paint,
        SKColor color, float alpha, float sigma)
    {
        if (alpha <= .004f) return;
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.15f, sigma));
        paint.Color = FoliaMath.WithAlpha(color, alpha);
        paint.MaskFilter = blur;
        canvas.DrawText(glyph.Text, x, y, glyph.Font, paint);
        paint.MaskFilter = null;
    }

    private void PaintMotes(SKCanvas canvas, float cx, float cy, float amount, in PartitaRow row, float alpha,
        in FoliaFrame frame, SKColor gold, SKColor goldHot, float time)
    {
        var size = _layout.BaseSize;
        using var paint = new SKPaint { IsAntialias = true };
        for (var k = 0; k < 11; k++)
        {
            var h1 = FoliaMath.Hash(_seed + row.Index * 113 + k * 19, 41);
            var h2 = FoliaMath.Hash(_seed + row.Index * 113 + k * 19, 43);
            var h3 = FoliaMath.Hash(_seed + row.Index * 113 + k * 19, 47);
            var speed = .32f + .48f * h1;
            var phase = FoliaMath.Fraction(time * speed + h2);
            var px = cx + (h1 - .5f) * size * (1.7f + .7f * phase) +
                     MathF.Sin(time * 1.1f + k * 1.7f + row.Phase) * size * .10f;
            var py = cy + size * (.28f - phase * 2.0f);
            var fade = MathF.Sin(phase * MathF.PI);
            var a = alpha * amount * fade * (.30f + .55f * h3);
            if (a <= .01f) continue;
            paint.Color = FoliaMath.WithAlpha(k % 4 == 0 ? goldHot : gold, a);
            var r = (.75f + 1.55f * h2) * size / 100f;
            canvas.DrawCircle(px, py, r, paint);
            if (k % 5 == 0)
            {
                paint.Color = FoliaMath.WithAlpha(goldHot, a * .8f);
                canvas.DrawCircle(px, py, r * .52f, paint);
                var arm = r * 2.4f;
                using var line = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = MathF.Max(.7f, r * .42f),
                    StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(goldHot, a * .65f)
                };
                canvas.DrawLine(px - arm, py, px + arm, py, line);
                canvas.DrawLine(px, py - arm, px, py + arm, line);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Crisp glyph pass
    // ------------------------------------------------------------------------------------------------------------

    private void PaintRowGlyphs(SKCanvas canvas, in PartitaRow row, in RowPose pose, in FoliaFrame frame, SKColor ink,
        SKColor gold, SKColor goldHot, float motion, float time)
    {
        if (pose.Alpha <= .004f) return;
        var glyphs = _layout.Line.Glyphs;
        var font = _layout.Font;
        var pos = frame.PositionMs;
        var size = font.Size;
        var localBaseline = font.BaselineAt(0f);
        var origin = glyphs[row.FirstGlyph].X + row.RawWidth * .5f;
        var reduce = frame.ReduceMotion;
        var sign = row.TickLeft ? -1f : 1f;

        canvas.Save();
        canvas.Translate(row.CenterX + pose.Dx, row.CenterY + pose.Dy);
        canvas.RotateDegrees(pose.Rot);
        canvas.Scale(pose.Scale, pose.Scale);
        using var paint = new SKPaint { IsAntialias = true };

        for (var g = row.FirstGlyph; g < row.LastGlyph; g++)
        {
            var glyph = glyphs[g];
            if (glyph.IsSpace) continue;
            var state = SampleGlyph(pos, in glyph, _layout.Line);
            var ord = _layout.UnitOrdinal[g];
            if (ord < 0) ord = 0;
            var revealT = reduce ? 1f : FoliaMath.Clamp01((float)((pos - (row.RevealStartMs + ord * 42d)) / 640d));
            var eG = reduce ? 1f : FoliaMath.EaseOutCubic(revealT);
            var glyphAlpha = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01(revealT * 1.65f));
            var a = glyphAlpha * pose.Alpha;
            if (a <= .004f) continue;

            var window = GlyphWindow(in glyph, _layout.Line);
            var passed = pos > window.End ? 1f : 0f;
            var baseAlpha = FoliaMath.Lerp(.84f, .90f, passed);
            var alpha = FoliaMath.Lerp(baseAlpha, 1f, state.Heat) * a;
            var color = FoliaMath.Mix(ink, gold, state.Heat);
            if (state.Heat > .01f) color = FoliaMath.Mix(color, goldHot, state.Heat * .38f);
            paint.Color = FoliaMath.WithAlpha(color, alpha);

            var gx = glyph.X - origin + (1f - eG) * sign * size * .22f;
            var by = localBaseline - state.Lift * size * .055f + (1f - eG) * size * .26f;
            var popMax = (_layout.UnitSize[g] <= 1 ? .155f : .105f) * (row.Hero ? 1.04f : 1f);
            var pop = 1f + popMax * state.Lift;
            var rotGlyph = (1f - eG) * sign * 2.2f + motion * MathF.Sin(time * 1.05f + g * 1.7f) * .9f * state.Lift;
            var cx = gx + glyph.Advance * .5f;
            var cy = localBaseline - size * .34f - state.Lift * size * .055f + (1f - eG) * size * .26f;

            if (MathF.Abs(pop - 1f) > .002f || MathF.Abs(rotGlyph) > .05f)
            {
                canvas.Save();
                canvas.Translate(cx, cy);
                canvas.RotateDegrees(rotGlyph);
                canvas.Scale(pop, pop);
                canvas.Translate(-cx, -cy);
                canvas.DrawText(glyph.Text, gx, by, glyph.Font, paint);
                canvas.Restore();
            }
            else
            {
                canvas.DrawText(glyph.Text, gx, by, glyph.Font, paint);
            }
        }

        canvas.Restore();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Auxiliary translation / romanization
    // ------------------------------------------------------------------------------------------------------------

    private void PaintAux(SKCanvas canvas, in FoliaFrame frame, SKColor ink, SKColor accent, SKColor shade)
    {
        var reduce = frame.ReduceMotion;
        var fade = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.ElapsedMs - 230d) / 620d)));
        fade *= 1f - FoliaMath.Smooth(FoliaMath.Clamp01(frame.Exit)) * .82f;
        if (fade <= .01f) return;
        var slide = reduce ? 0f : (1f - fade) * _layout.BaseSize * .12f;
        var w = frame.W;

        if (_layout.Translation is { } translation)
        {
            var x = (w - translation.Width) * .5f;
            var y = translation.BaselineY + slide;
            var tint = FoliaMath.Mix(ink, accent, .36f);
            using var shadow = new SKPaint { IsAntialias = true };
            using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.6f, translation.Font.Size * .24f)))
            {
                shadow.Color = FoliaMath.WithAlpha(shade, (frame.Light ? .42f : .52f) * fade);
                shadow.MaskFilter = blur;
                translation.Font.Draw(canvas, translation.Text, x, y, shadow, translation.LetterSpacing);
            }

            using var paint = new SKPaint
            {
                IsAntialias = true, Color = FoliaMath.WithAlpha(tint, (frame.Light ? .88f : .92f) * fade)
            };
            translation.Font.Draw(canvas, translation.Text, x, y, paint, translation.LetterSpacing);
        }

        if (_layout.Romanization is { } roman)
        {
            var x = (w - roman.Width) * .5f;
            var y = roman.BaselineY + slide;
            using var paint = new SKPaint
            {
                IsAntialias = true, Color = FoliaMath.WithAlpha(FoliaMath.Mix(ink, accent, .62f), .72f * fade)
            };
            roman.Font.Draw(canvas, roman.Text, x, y, paint, roman.LetterSpacing);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Timing sampling
    // ------------------------------------------------------------------------------------------------------------

    private static (double Start, double End) GlyphWindow(in FoliaGlyph glyph, FoliaLine line)
    {
        if (glyph.Timing is { } timing) return (timing.StartTimeMs, Math.Max(timing.EndTimeMs, timing.StartTimeMs + 90d));
        var width = MathF.Max(1f, line.Width);
        var start = line.StartMs + glyph.X / width * line.DurationMs;
        var end = line.StartMs + (glyph.X + glyph.Advance) / width * line.DurationMs;
        return (start, Math.Max(end, start + 90d));
    }

    /// <summary>
    /// Per-glyph karaoke envelopes: a quick warm-up when the syllable starts, a strong halo and lift while it is
    /// being sung, then an amber-to-white cool-down with a lingering glow.
    /// </summary>
    private static GlyphState SampleGlyph(double pos, in FoliaGlyph glyph, FoliaLine line)
    {
        var window = GlyphWindow(in glyph, line);
        var start = window.Start;
        var end = window.End;
        float heat;
        float glow;
        float lift;
        if (pos < start)
        {
            heat = 0f;
            glow = .30f * FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - (start - 170d)) / 170d)));
            lift = .35f * FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - (start - 90d)) / 160d)));
        }
        else if (pos <= end)
        {
            heat = FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - start) / 95d)));
            glow = .30f + .70f * FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - start) / 150d)));
            lift = .35f + .65f * FoliaMath.Smooth(FoliaMath.Clamp01((float)((pos - (start - 60d)) / 110d)));
        }
        else
        {
            var after = (float)(pos - end);
            heat = MathF.Exp(-after / 340f);
            glow = MathF.Exp(-after / 480f);
            lift = MathF.Exp(-after / 210f);
        }

        return new GlyphState(FoliaMath.Clamp01(heat), FoliaMath.Clamp01(glow), FoliaMath.Clamp01(lift));
    }
}
