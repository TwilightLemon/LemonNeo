using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Claddagh;

internal readonly record struct CladdaghGlyphSample(float Highlight, float Lift, float Glow, float Scale, float Flash);

/// <summary>A line of lyrics fitted to the orbit: measured graphemes, their ring angles, focus keys and karaoke sampling.</summary>
internal sealed class CladdaghLineLayout : IDisposable
{
    private readonly int[] _keyOfGlyph;
    private readonly int[] _localIndex;
    private readonly int[] _localCount;
    private readonly float _overshootPx;

    private CladdaghLineLayout(FoliaText font, FoliaLine line, float size, float arcScale, float radius, float[] centerX,
        int[] keyOfGlyph, int[] localIndex, int[] localCount, Key[] keys)
    {
        Font = font;
        Line = line;
        Size = size;
        ArcScale = arcScale;
        Radius = radius;
        CenterX = centerX;
        _keyOfGlyph = keyOfGlyph;
        _localIndex = localIndex;
        _localCount = localCount;
        Keys = keys;
        Baseline = font.BaselineAt(0f);
        _overshootPx = radius * .38f;
        var first = -1;
        var last = -1;
        for (var i = 0; i < line.Glyphs.Count; i++)
        {
            if (line.Glyphs[i].IsSpace) continue;
            if (first < 0) first = i;
            last = i;
        }

        FirstGlyph = Math.Max(0, first);
        LastGlyph = Math.Max(0, last);
        ArcSpan = line.Width * arcScale / MathF.Max(1f, radius);
    }

    public FoliaText Font { get; }
    public FoliaLine Line { get; }
    public float Size { get; }
    public float ArcScale { get; }
    public float Radius { get; }
    public float Baseline { get; }
    public float[] CenterX { get; }
    public Key[] Keys { get; }
    public int FirstGlyph { get; }
    public int LastGlyph { get; }
    public float ArcSpan { get; }
    public float Width => Line.Width;
    public bool Long => ArcSpan > 2.02f;

    public readonly record struct Key(float StartMs, float EndMs, float CenterX, int FirstGlyph, int LastGlyph,
        LyricAnimationTiming Timing);

    public static CladdaghLineLayout Create(in LyricEffectFrame source, Typeface typeface, FontWeight weight, float radius,
        float unit)
    {
        var text = source.Line.Text ?? string.Empty;
        var visual = VisualLength(text);
        float baseSize, maxSpan, minSize;
        if (visual <= 10.5f)
        {
            baseSize = 68f * unit;
            maxSpan = 1.96f;
            minSize = 40f * unit;
        }
        else if (visual <= 16f)
        {
            baseSize = 58f * unit;
            maxSpan = 2.16f;
            minSize = 36f * unit;
        }
        else if (visual <= 26f)
        {
            baseSize = 48f * unit;
            maxSpan = 2.52f;
            minSize = 32f * unit;
        }
        else
        {
            baseSize = 40f * unit;
            maxSpan = 3.36f;
            minSize = 26f * unit;
        }

        var size = MathF.Max(minSize, baseSize);
        FoliaText? font = null;
        FoliaLine? line = null;
        for (var attempt = 0; attempt < 7; attempt++)
        {
            font = new FoliaText(typeface, size, weight);
            line = FoliaLine.Create(source, font, size * .085f, size * .24f);
            var span = line.Width / MathF.Max(1f, radius);
            if (span <= maxSpan || size <= minSize + .01f) break;
            var next = MathF.Max(minSize, size * maxSpan / span * .985f);
            if (next >= size - .05f) break;
            font.Dispose();
            font = null;
            line = null;
            size = next;
        }

        if (font is null || line is null)
        {
            font = new FoliaText(typeface, size, weight);
            line = FoliaLine.Create(source, font, size * .085f, size * .24f);
        }

        var glyphs = line.Glyphs;
        var count = glyphs.Count;
        var arcSpan = line.Width / MathF.Max(1f, radius);
        var arcScale = arcSpan > maxSpan ? maxSpan / arcSpan : 1f;

        var centerX = new float[count];
        for (var i = 0; i < count; i++) centerX[i] = glyphs[i].X + glyphs[i].Advance * .5f;

        var known = new List<LyricAnimationTiming>();
        for (var i = 0; i < count; i++)
        {
            if (glyphs[i].Timing is { } timing && !known.Contains(timing)) known.Add(timing);
        }

        LyricAnimationTiming? FindTiming(int index)
        {
            var g = glyphs[index];
            if (g.Timing is { } exact) return exact;
            for (var k = 0; k < known.Count; k++)
            {
                var t = known[k];
                if (g.Start >= t.Start && g.Start < t.Start + t.Length) return t;
            }

            return null;
        }

        var keyOf = new int[count];
        var localIndex = new int[count];
        var localCount = new int[count];
        Array.Fill(keyOf, -1);
        var builders = new List<(LyricAnimationTiming Timing, int First, int Last)>();
        var current = -1;
        for (var i = 0; i < count; i++)
        {
            if (glyphs[i].IsSpace) continue;
            LyricAnimationTiming timing;
            if (FindTiming(i) is { } found)
            {
                timing = found;
            }
            else
            {
                var frac = Math.Clamp(centerX[i] / MathF.Max(1f, line.Width), 0f, 1f);
                var start = line.StartMs + frac * line.DurationMs;
                var span = Math.Max(130d, line.DurationMs / Math.Max(2, count) * .82d);
                var end = Math.Min(line.EndMs, start + span);
                timing = new LyricAnimationTiming(glyphs[i].Start, glyphs[i].Length, start, end, start,
                    start + Math.Min(760d, Math.Max(180d, end - start)), false, start, end, glyphs[i].Start);
            }

            if (current >= 0 && builders[current].Timing.Equals(timing))
            {
                builders[current] = (timing, builders[current].First, i);
            }
            else
            {
                builders.Add((timing, i, i));
                current = builders.Count - 1;
            }

            keyOf[i] = current;
        }

        var keys = new Key[builders.Count];
        var order = 0;
        for (var k = 0; k < builders.Count; k++)
        {
            var b = builders[k];
            var index = 0;
            var total = 0;
            for (var i = b.First; i <= b.Last; i++)
                if (!glyphs[i].IsSpace) total++;
            for (var i = b.First; i <= b.Last; i++)
            {
                if (glyphs[i].IsSpace) continue;
                localIndex[i] = index++;
                localCount[i] = total;
            }

            var cx = (centerX[b.First] + centerX[b.Last]) * .5f;
            keys[order++] = new Key((float)b.Timing.StartTimeMs, (float)b.Timing.EndTimeMs, cx, b.First, b.Last, b.Timing);
        }

        return new CladdaghLineLayout(font, line, size, arcScale, radius, centerX, keyOf, localIndex, localCount, keys);
    }

    private static float VisualLength(string text)
    {
        var total = 0f;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) total += .30f;
            else if (FoliaLine.IsCjkChar(c)) total += 1f;
            else total += .52f;
        }

        return total;
    }

    /// <summary>Where the current word sits along the line in pixels (the ring scrolls to keep it at the near point).</summary>
    public float FocusX(double positionMs)
    {
        var keys = Keys;
        if (keys.Length == 0) return 0f;
        var last = keys.Length - 1;
        if (positionMs <= keys[0].StartMs) return keys[0].CenterX;
        if (positionMs >= keys[last].StartMs)
        {
            var p = (float)Math.Clamp((positionMs - keys[last].StartMs) / Math.Max(1d, Line.EndMs - keys[last].StartMs), 0d, 1d);
            var extra = (Line.Width * .5f - keys[last].CenterX) + _overshootPx;
            return keys[last].CenterX + extra * p;
        }

        for (var i = 0; i < last; i++)
        {
            var a = keys[i];
            var b = keys[i + 1];
            if (positionMs < a.StartMs) return a.CenterX;
            if (positionMs < b.StartMs)
            {
                var span = b.StartMs - a.StartMs;
                var f = span <= .5f ? 0f : (float)((positionMs - a.StartMs) / span);
                return FoliaMath.Lerp(a.CenterX, b.CenterX, FoliaMath.Clamp01(f));
            }
        }

        return keys[last].CenterX;
    }

    public CladdaghGlyphSample Sample(int glyphIndex, double position)
    {
        var key = _keyOfGlyph[glyphIndex];
        if (key < 0) return new CladdaghGlyphSample(0f, 0f, 0f, 1f, 0f);
        var timing = Keys[key].Timing;
        float startMs = (float)timing.StartTimeMs;
        var endMs = (float)timing.EndTimeMs;
        float highlight, lift, glow, scale;
        var members = _localCount[glyphIndex];
        var order = _localIndex[glyphIndex];
        if (members <= 1)
        {
            var shared = timing.Sample(position);
            highlight = (float)shared.Highlight;
            lift = (float)shared.Lift;
            glow = (float)shared.Glow;
            scale = (float)shared.Scale;
            if (!timing.IsEmphasized)
            {
                var ph = FoliaMath.Clamp01((float)((position - timing.StartTimeMs) / Math.Max(1d, timing.EndTimeMs - timing.StartTimeMs)));
                var arch = FoliaMath.Arch(ph);
                glow = MathF.Max(glow, arch * .88f);
                lift = MathF.Max(lift, .036f * arch);
                scale = 1f + .05f * arch;
                if (position >= timing.EndTimeMs)
                {
                    highlight = 1f;
                    lift = 0f;
                    glow = 0f;
                    scale = 1f;
                }
            }
        }
        else
        {
            // A provider word with shared timing (common for western words): let the light travel across its letters.
            var groupEnd = MathF.Max(endMs, startMs + 90f);
            var step = (groupEnd - startMs) / members;
            startMs += step * order;
            var subEnd = startMs + step;
            highlight = FoliaMath.Clamp01((float)((position - startMs) / MathF.Max(1f, subEnd - startMs)));
            var ph = highlight;
            var arch = FoliaMath.Arch(ph);
            lift = .03f * FoliaMath.Smooth(ph / .55f) + arch * .075f;
            glow = arch * (.55f + .45f * ph);
            scale = 1f + .05f * arch;
        }

        var age = (float)(position - startMs) / 1000f;
        var flash = age >= 0f && age < .9f ? MathF.Exp(-age / .15f) : 0f;
        return new CladdaghGlyphSample(highlight, lift, glow, scale, flash);
    }

    public void Dispose() => Font.Dispose();
}

/// <summary>How one ring line is placed for this frame: rotation offset, focus, fades and entrance.</summary>
internal readonly record struct CladdaghLinePaint(float RotOffset, float FocusX, float LineDiff, float PastFade, float Entry,
    bool IsActive, bool IsPrev, bool Stagger, float ElapsedMs);

/// <summary>Paints ring typography: per-glyph placement on the tilted orbit, karaoke reveal, flash bloom and depth fade.</summary>
internal static class CladdaghRingText
{
    public const float PreRoll = .58f;
    public const float FocusWindow = .74f;
    public const float FocusPowerBoost = .38f;

    private struct GlyphState
    {
        public SKPoint Pos;
        public float Scale;
        public float TiltDeg;
        public float Alpha;
        public SKColor Color;
        public float HaloAlpha;
        public float HaloSigma;
        public float BlurSigma;
        public float Reach;
    }

    /// <summary>Critically-ish damped spring (a small overshoot) that brings the next line around the wheel.</summary>
    public static float Spring(float seconds)
    {
        if (seconds <= 0f) return 0f;
        const float w0 = 9.2f;
        const float z = .80f;
        var root = MathF.Sqrt(1f - z * z);
        var wd = w0 * root;
        var decay = MathF.Exp(-z * w0 * seconds);
        var value = 1f - decay * (MathF.Cos(wd * seconds) + (z / root) * MathF.Sin(wd * seconds));
        return Math.Clamp(value, 0f, 1.12f);
    }

    /// <summary>
    /// The wheel angle for this frame. During the last 380 ms of a line its exit eases the outgoing line past the near
    /// point while the next line swings in over the top; once the new line starts the spring settles the remaining 42%.
    /// </summary>
    public static float PhaseFor(in FoliaFrame frame)
    {
        if (frame.ReduceMotion) return 1f;
        if (frame.Exit > .001f) return 1f + PreRoll * FoliaMath.EaseInOutCubic(frame.Exit);
        if (frame.Index == 0) return 1f;
        return PreRoll + (1f - PreRoll) * Spring((float)(frame.ElapsedMs / 1000d));
    }

    public static void Paint(SKCanvas canvas, in FoliaFrame frame, in CladdaghStage s, CladdaghLineLayout lay,
        in CladdaghLinePaint p, float focusBoost)
    {
        var glyphs = lay.Line.Glyphs;
        var k = s.Kit;
        var baseline = lay.Baseline;
        var count = glyphs.Count;
        var focusWindow = FocusWindow;

        if (p.IsActive && !s.Reduce)
        {
            // a soft pool of light under the word being sung
            var c = s.Orbit.Point(p.RotOffset, 1f + .012f * s.Beat + .010f * s.Bass);
            FoliaDraw.Radial(canvas, c.X, c.Y, lay.Size * (2.45f + .5f * s.Beat), k.Glow,
                (.070f + .070f * s.Beat + .035f * s.Bass) * k.GlowScale, .74f);
        }

        using (var halo = new SKPaint { IsAntialias = true })
        {
            for (var i = 0; i < count; i++)
            {
                if (!TryState(frame, s, lay, p, focusWindow, focusBoost, i, out var st) || st.HaloAlpha <= .012f) continue;
                halo.Color = FoliaMath.WithAlpha(k.Glow, st.HaloAlpha);
                halo.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.2f, st.HaloSigma));
                var g = glyphs[i];
                canvas.Save();
                canvas.Translate(st.Pos.X, st.Pos.Y);
                canvas.RotateDegrees(st.TiltDeg);
                canvas.Scale(st.Scale, st.Scale);
                canvas.DrawText(g.Text, -g.Advance * .5f, baseline, g.Font, halo);
                canvas.Restore();
            }
        }

        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            if (!TryState(frame, s, lay, p, focusWindow, focusBoost, i, out var st)) continue;
            paint.Color = st.Color;
            paint.MaskFilter = st.BlurSigma > .25f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, st.BlurSigma) : null;
            var g = glyphs[i];
            canvas.Save();
            canvas.Translate(st.Pos.X, st.Pos.Y);
            canvas.RotateDegrees(st.TiltDeg);
            canvas.Scale(st.Scale, st.Scale);
            canvas.DrawText(g.Text, -g.Advance * .5f, baseline, g.Font, paint);
            canvas.Restore();
        }
    }

    private static bool TryState(in FoliaFrame frame, in CladdaghStage s, CladdaghLineLayout lay, in CladdaghLinePaint p,
        float focusWindow, float focusBoost, int i, out GlyphState st)
    {
        st = default;
        var glyphs = lay.Line.Glyphs;
        var g = glyphs[i];
        if (g.IsSpace) return false;
        var sample = lay.Sample(i, frame.PositionMs);
        var o = s.Orbit;
        var k = s.Kit;
        var delta = (lay.CenterX[i] - p.FocusX) * lay.ArcScale / o.Rx;
        var theta = p.RotOffset + delta;
        var cosT = MathF.Cos(theta);
        var D = (cosT + 1f) * .5f;
        var F = MathF.Pow(1f - FoliaMath.Clamp01(MathF.Abs(delta) / focusWindow), 1.55f);
        var af = FoliaMath.Clamp01(1f - p.LineDiff);
        var windowFade = FoliaMath.Clamp01(2f - p.LineDiff);

        var rScale = 1f + (s.Reduce ? 0f : .010f * MathF.Sin(s.Time * .52f)) + .018f * s.Beat + .010f * s.Bass;
        var off = o.Offset(theta, rScale);
        var ghostDepth = .505f + .13f * D;
        var activeDepth = .755f + .245f * MathF.Pow(D, .8f);
        var depth = FoliaMath.Lerp(ghostDepth, activeDepth, af);
        var breathe = p.IsActive && !s.Reduce ? 1f + .012f * MathF.Sin(s.Time * 1.55f + i * .8f) : 1f;
        var scale = depth * (1f + focusBoost * af * F) * sample.Scale * breathe * (1f + sample.Flash * .045f * af);

        var tangent = o.TangentAngle(theta) * (180f / MathF.PI);
        while (tangent > 90f) tangent -= 180f;
        while (tangent < -90f) tangent += 180f;
        var tilt = Math.Clamp(tangent * (.45f + .55f * D), -40f, 40f);

        var reach = FoliaMath.Smooth(sample.Highlight);
        var ghostBase = .40f + .30f * MathF.Pow(D, 1.2f);
        var activeBase = .56f + .44f * MathF.Pow(D, .8f);
        var baseOp = FoliaMath.Lerp(ghostBase, activeBase, af);
        var focusOp = FoliaMath.Lerp(.92f, .80f + .20f * F, af);
        var reachOp = .86f + .14f * reach;
        var alpha = baseOp * focusOp * reachOp * windowFade * p.PastFade * p.Entry;
        if (p.Stagger)
        {
            alpha *= .14f + .86f * FoliaMath.Smooth(FoliaMath.Clamp01((p.ElapsedMs - MathF.Min(i, 8) * 34f) / 470f));
        }

        if (p.LineDiff > .02f)
        {
            var threshold = 1f - 1.2f * FoliaMath.Clamp01((p.LineDiff - .30f) / .60f);
            if (cosT > threshold) alpha *= FoliaMath.Clamp01(1f - (cosT - threshold) / .15f);
        }

        alpha = FoliaMath.Clamp01(alpha);
        if (alpha <= .006f) return false;

        var blur = (1f - af) * (1.05f + 1.7f * (1f - D));
        if (p.IsActive && D < .42f) blur += (.42f - D) * 2.6f;

        var liftPx = (sample.Lift * 1.55f + (p.IsActive ? .022f * F * (.45f + .55f * s.Beat) : 0f)) * lay.Size * (af * .92f + .08f);
        if (p.IsActive && !s.Reduce) liftPx += MathF.Sin(s.Time * 1.32f + i * .92f) * lay.Size * .011f * F;
        var normal = o.Normal(theta);

        var col = FoliaMath.Mix(k.Unsung, k.Sung, reach);
        if (sample.Flash > .01f && sample.Highlight > .001f)
        {
            col = FoliaMath.Mix(col, k.Hot, FoliaMath.Clamp01(sample.Flash * .66f * (.35f + .65f * af)));
        }

        col = FoliaMath.Mix(col, k.Ghost, (1f - af) * .58f);

        var halo = FoliaMath.Clamp01(af * (F * (.36f + .36f * reach + .68f * sample.Flash) + .20f * sample.Glow * F +
                                             .05f * D)) * .62f * windowFade * p.PastFade * p.Entry * k.GlowScale;
        if (p.Stagger)
        {
            halo *= .14f + .86f * FoliaMath.Smooth(FoliaMath.Clamp01((p.ElapsedMs - MathF.Min(i, 8) * 34f) / 470f));
        }

        st.Pos = new SKPoint(s.Cx + off.X + normal.X * liftPx, s.Cy + off.Y + normal.Y * liftPx);
        st.Scale = scale;
        st.TiltDeg = tilt;
        st.Alpha = alpha;
        st.Color = FoliaMath.WithAlpha(col, alpha);
        st.Reach = reach;
        st.HaloAlpha = halo * .92f;
        st.HaloSigma = lay.Size * (.16f + .11f * sample.Flash + .05f * F);
        st.BlurSigma = blur;
        return true;
    }

    /// <summary>Bounding box of the painted active line in stage coordinates (used for the seek hit target).</summary>
    public static SKRect HitBounds(in FoliaFrame frame, in CladdaghStage s, CladdaghLineLayout lay, in CladdaghLinePaint p,
        float focusBoost)
    {
        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;
        for (var i = 0; i < lay.Line.Glyphs.Count; i++)
        {
            if (!TryState(frame, s, lay, p, FocusWindow, focusBoost, i, out var st)) continue;
            var pad = lay.Size * st.Scale * .62f;
            minX = MathF.Min(minX, st.Pos.X - pad);
            maxX = MathF.Max(maxX, st.Pos.X + pad);
            minY = MathF.Min(minY, st.Pos.Y - pad);
            maxY = MathF.Max(maxY, st.Pos.Y + pad);
        }

        if (minX > maxX) return SKRect.Empty;
        return new SKRect(minX, minY, maxX, maxY);
    }
}
