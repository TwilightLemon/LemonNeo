using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

/// <summary>
/// Hero typography for Lumiere: a Mincho display face fitted to one or two centred rows, a per-glyph light-up wave,
/// golden karaoke reach with layered bloom, a travelling sheen, a soft tracking pool and onset sparkles. The layout
/// is fitted once in the constructor; painting only reads immutable fields and the frame snapshot.
/// </summary>
internal sealed class LumiereType : IDisposable
{
    private const float LetterEm = .018f;
    private const float WordEm = .10f;
    private const float EnterLeadMs = 380f;
    private const float EnterSpanMs = 480f;
    private const float EnterRowStaggerMs = 240f;
    private const float EnterGlyphStaggerMs = 210f;

    private readonly float _w, _h, _size, _centerY, _blockTop, _blockBottom, _blockWidth, _rowPitch;
    private readonly float _progressY, _progressW;
    private readonly int _seed;
    private readonly bool _light, _reduce, _hasText, _hasAux;
    private readonly FoliaText? _font;
    private readonly FoliaLine? _line;
    private readonly Glyph[] _glyphs;
    private readonly Row[] _rows;
    private readonly float _lineStart, _lineEnd;
    private FoliaText? _auxFont;
    private FoliaText? _romanFont;
    private string? _auxText;
    private string? _romanText;
    private float _auxX, _auxW, _auxCy, _auxBaseline, _auxSize;
    private float _romanX, _romanW, _romanCy, _romanBaseline;

    public Rect KeepOut { get; }
    public Rect Hit { get; }

    private struct Glyph
    {
        public FoliaGlyph Shaped;
        public float X, Baseline, CenterX, CenterY;
        public int Order;
        public float RowFrac, AllFrac;
        public float StartMs, EndMs, EnterAt;
        public float Phase, Tilt, Drift, Seed;
    }

    private sealed class Row
    {
        public int First, Last, Count;
        public float Left, Width, CenterY, Baseline;
    }

    private struct GlyphState
    {
        public float Reach, Wake, Current, Flash, After, Spark, ExitT, Lift, Scale;
        public float Dx, Dy, Sx, Rot, ColorReach, Alpha, SparkAge;
    }

    public LumiereType(in FoliaFrame frame)
    {
        _w = frame.W;
        _h = frame.H;
        _light = frame.Light;
        _reduce = frame.ReduceMotion;
        _seed = unchecked((int)((uint)frame.Seed * 2654435761u) ^ (frame.Index * 7919 + 17));
        var translation = frame.Translation?.Trim() ?? string.Empty;
        var romanization = frame.Romanization?.Trim() ?? string.Empty;
        _hasAux = translation.Length > 0 || romanization.Length > 0;

        var weight = FontWeight.Bold;
        var typeface = new Typeface(new FontFamily(DisplayFamily(in frame)), FontStyle.Normal, weight);
        var raw = frame.Text ?? string.Empty;
        var maxW = _w * .86f;
        var singleCap = MathF.Min(_h * .335f, _w * .30f);
        var doubleCap = MathF.Min(_h * .30f, _w * .28f);

        var rowCount = 1;
        var breakAt = 0;
        var size = MathF.Min(singleCap, MathF.Max(12f, _h * .12f));
        var visibleCount = 0;
        var probe = new FoliaText(typeface, 100f, weight);
        try
        {
            var shape = probe.Shape(raw, 100f * LetterEm, 100f * WordEm);
            var visible = new List<int>();
            for (var i = 0; i < shape.Count; i++)
                if (!shape[i].IsSpace) visible.Add(i);
            visibleCount = visible.Count;
            if (visibleCount > 0)
            {
                float RowWidth(int a, int b)
                {
                    var first = -1;
                    var last = -1;
                    for (var i = a; i < b; i++)
                    {
                        if (shape[i].IsSpace) continue;
                        if (first < 0) first = i;
                        last = i;
                    }

                    return first < 0 ? 0f : shape[last].X + shape[last].Advance - shape[first].X;
                }

                var singleW = RowWidth(0, shape.Count);
                var singleSize = MathF.Min(singleCap, maxW * 100f / MathF.Max(1f, singleW));
                var cjkCount = 0;
                foreach (var v in visible)
                    if (shape[v].IsCjk) cjkCount++;
                var threshold = MathF.Min(_h * .17f, _w * .125f);
                if (cjkCount >= visibleCount * .6f) threshold = MathF.Min(threshold, _w * .092f);

                var bestScore = float.MaxValue;
                var bestBreak = -1;
                var bestSize = 0f;
                for (var g = 1; g < shape.Count; g++)
                {
                    if (shape[g].IsSpace) continue;
                    var wA = RowWidth(0, g);
                    var wB = RowWidth(g, shape.Count);
                    if (wA <= 0f || wB <= 0f) continue;
                    var leftSpace = shape[g - 1].IsSpace;
                    var cjkBoundary = shape[g - 1].IsCjk || shape[g].IsCjk;
                    if (!leftSpace && !cjkBoundary) continue;
                    if (cjkBoundary && !leftSpace && (IsClosing(shape[g].Text) || IsOpening(shape[g - 1].Text))) continue;
                    var widest = MathF.Max(wA, wB);
                    var candidate = MathF.Min(doubleCap, maxW * 100f / MathF.Max(1f, widest));
                    var balance = MathF.Abs(wA - wB) / MathF.Max(1f, widest);
                    var score = widest * (1f + .10f * balance);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestBreak = g;
                        bestSize = candidate;
                    }
                }

                if (bestBreak > 0 && singleSize < threshold && bestSize > singleSize * 1.16f)
                {
                    rowCount = 2;
                    breakAt = bestBreak;
                    size = bestSize;
                }
                else
                {
                    rowCount = 1;
                    breakAt = shape.Count;
                    size = singleSize;
                }
            }
        }
        finally
        {
            probe.Dispose();
        }

        size = MathF.Max(12f, size);
        _size = size;
        _hasText = visibleCount > 0;
        _centerY = _h * (_hasAux ? .452f : .476f);

        if (_hasText)
        {
            _font = new FoliaText(typeface, size, weight);
            _line = FoliaLine.Create(frame.Source, _font, size * LetterEm, size * WordEm);
            _lineStart = (float)_line.StartMs;
            _lineEnd = (float)_line.EndMs;
            var all = _line.Glyphs;
            var split = rowCount == 2 ? Math.Clamp(breakAt, 1, Math.Max(1, all.Count - 1)) : all.Count;
            var rows = new List<Row>(2);
            if (rowCount == 2)
            {
                AddRow(rows, all, 0, split);
                AddRow(rows, all, split, all.Count);
            }
            else
            {
                AddRow(rows, all, 0, all.Count);
            }

            var actualRows = rows.Count;
            var pitch = actualRows > 1 ? size * 1.16f : 0f;
            var maxWidth = 0f;
            for (var r = 0; r < actualRows; r++)
            {
                var row = rows[r];
                row.CenterY = _centerY + (r - (actualRows - 1) * .5f) * pitch;
                row.Baseline = _font.BaselineAt(row.CenterY) - size * .034f;
                row.Left = (_w - row.Width) * .5f;
                maxWidth = MathF.Max(maxWidth, row.Width);
            }

            var total = 0;
            foreach (var row in rows) total += row.Count;
            var glyphs = new List<Glyph>(total);
            var order = 0;
            for (var r = 0; r < actualRows; r++)
            {
                var row = rows[r];
                var firstX = all[row.First].X;
                var forRow = 0;
                for (var i = row.First; i < row.Last; i++)
                {
                    var shaped = all[i];
                    if (shaped.IsSpace) continue;
                    var x = row.Left + (shaped.X - firstX);
                    var timing = shaped.Timing;
                    var startMs = timing?.StartTimeMs ??
                                  (_line.StartMs + (double)shaped.X / MathF.Max(1f, _line.Width) * _line.DurationMs);
                    var endMs = timing?.EndTimeMs ??
                                (_line.StartMs + (shaped.X + shaped.Advance) / (double)MathF.Max(1f, _line.Width) * _line.DurationMs);
                    if (endMs <= startMs + 40d) endMs = startMs + Math.Max(240d, _line.DurationMs * .16d);
                    var rowFrac = row.Count <= 1 ? 0f : forRow / (float)(row.Count - 1);
                    var allFrac = total <= 1 ? 0f : order / (float)(total - 1);
                    glyphs.Add(new Glyph
                    {
                        Shaped = shaped, X = x, Baseline = row.Baseline, CenterX = x + shaped.Advance * .5f,
                        CenterY = row.CenterY, Order = order, RowFrac = rowFrac, AllFrac = allFrac,
                        StartMs = (float)startMs, EndMs = (float)endMs,
                        EnterAt = _lineStart - EnterLeadMs + r * EnterRowStaggerMs + rowFrac * EnterGlyphStaggerMs,
                        Phase = R(order * 7 + 1) * FoliaMath.Tau, Tilt = S(order * 7 + 2) * 1.35f,
                        Drift = R(order * 7 + 3), Seed = R(order * 7 + 4)
                    });
                    order++;
                    forRow++;
                }
            }

            _glyphs = glyphs.ToArray();
            _rows = rows.ToArray();
            _rowPitch = pitch;
            _blockWidth = maxWidth;
            var visualH = pitch + size * .98f;
            _blockTop = _centerY - visualH * .5f;
            _blockBottom = _centerY + visualH * .5f;
            _progressW = MathF.Min(MathF.Max(maxWidth * .74f, _w * .32f), _w * .62f);
            _progressY = MathF.Min(_blockBottom + MathF.Max(17f, _h * .040f), _h * .80f);
        }
        else
        {
            _glyphs = [];
            _rows = [];
            _rowPitch = 0f;
            _blockWidth = _w * .50f;
            _blockTop = _h * .40f;
            _blockBottom = _h * .56f;
            _lineStart = (float)frame.PositionMs - (float)frame.ElapsedMs;
            _lineEnd = _lineStart + MathF.Max(1000f, (float)frame.DurationMs);
            _progressW = _w * .32f;
            _progressY = _h * .62f;
        }

        var visual = _rowPitch + _size * .98f;
        KeepOut = new Rect(
            Math.Clamp(_w * .5f - _blockWidth * .5f - _size * .22f, 0, _w),
            Math.Clamp(_blockTop - _size * .16f, 0, _h),
            Math.Min(_blockWidth + _size * .44f, _w),
            Math.Min(visual + _size * .32f, _h));
        Hit = new Rect(
            Math.Clamp(_w * .5f - _blockWidth * .5f - _size * .12f, 0, _w),
            Math.Clamp(_blockTop - _size * .08f, 0, _h),
            Math.Min(_blockWidth + _size * .24f, _w),
            Math.Min(visual + _size * .16f, _h));

        // Auxiliary lines are fitted up front so Paint never swaps fonts.
        var auxSize = Math.Clamp(MathF.Min(_w * .0255f, _h * .038f), 13f, 30f);
        var maxAuxW = _w * .76f;
        if (translation.Length > 0)
        {
            _auxFont = Fitted(frame.Typeface, FontWeight.Medium, translation, auxSize, .022f, maxAuxW, out _auxW);
            _auxText = translation;
            _auxSize = _auxFont.Size;
            _auxX = (_w - _auxW) * .5f;
        }

        if (romanization.Length > 0)
        {
            _romanFont = Fitted(frame.Typeface, FontWeight.Medium, romanization, auxSize * .70f, .055f, maxAuxW, out _romanW);
            _romanText = romanization;
            _romanX = (_w - _romanW) * .5f;
        }

        if (_auxFont is not null && _romanFont is not null)
        {
            _auxCy = _h * .860f;
            _romanCy = _h * .914f;
        }
        else if (_auxFont is not null)
        {
            _auxCy = _h * .884f;
            _romanCy = 0f;
        }
        else if (_romanFont is not null)
        {
            _romanCy = _h * .890f;
            _auxCy = 0f;
        }

        if (_auxFont is not null) _auxBaseline = _auxFont.BaselineAt(_auxCy);
        if (_romanFont is not null) _romanBaseline = _romanFont.BaselineAt(_romanCy);
    }

    private static void AddRow(List<Row> rows, IReadOnlyList<FoliaGlyph> all, int from, int to)
    {
        var first = -1;
        var last = -1;
        var count = 0;
        for (var i = from; i < to; i++)
        {
            if (all[i].IsSpace) continue;
            if (first < 0) first = i;
            last = i;
            count++;
        }

        if (first < 0 || last < first) return;
        rows.Add(new Row
        {
            First = first, Last = last + 1, Count = count,
            Width = all[last].X + all[last].Advance - all[first].X
        });
    }

    private float R(int i) => FoliaMath.Hash(_seed + i * 131, 23);

    private float S(int i) => R(i) * 2f - 1f;

    private static string DisplayFamily(in FoliaFrame frame)
    {
        var fallback = frame.Typeface.FontFamily.Name;
        if (string.IsNullOrWhiteSpace(fallback)) fallback = "Segoe UI";
        ReadOnlySpan<string> candidates = ["Noto Serif SC", "Noto Serif JP", "Yu Mincho", "Georgia"];
        foreach (var candidate in candidates)
        {
            try
            {
                using var match = SKFontManager.Default.MatchFamily(candidate,
                    new SKFontStyle((SKFontStyleWeight)700, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));
                if (match is not null) return candidate;
            }
            catch
            {
                // Candidate family unavailable: keep looking, then fall back to the document typeface.
            }
        }

        return fallback;
    }

    private static bool IsClosing(string element)
    {
        if (element.Length == 0) return false;
        return "，。、！？；：）】》」』”’…—·,.!?;:)]}".IndexOf(element[0]) >= 0;
    }

    private static bool IsOpening(string element)
    {
        if (element.Length == 0) return false;
        return "（【《「『“‘([{".IndexOf(element[0]) >= 0;
    }

    private static FoliaText Fitted(Typeface typeface, FontWeight weight, string text, float size, float letterEm,
        float maxWidth, out float width)
    {
        var font = new FoliaText(typeface, size, weight);
        width = font.Measure(text, font.Size * letterEm);
        if (width > maxWidth && width > 0f)
        {
            var fitted = MathF.Max(10f, size * maxWidth / width * .985f);
            font.Dispose();
            font = new FoliaText(typeface, fitted, weight);
            width = font.Measure(text, font.Size * letterEm);
        }

        return font;
    }

    /// <summary>Smoothed horizontal singing position along the rows, averaged over the last quarter second.</summary>
    private (float X, float Y) TrackingSpot(float positionMs)
    {
        var count = _glyphs.Length;
        if (count == 0) return (_w * .5f, _centerY);
        var samples = _reduce ? 1 : 6;
        var sx = 0f;
        var sy = 0f;
        for (var s = 0; s < samples; s++)
        {
            var t = positionMs - s * 52f;
            var q = 0f;
            for (var i = 0; i < count; i++)
            {
                var g = _glyphs[i];
                var span = MathF.Max(1f, g.EndMs - g.StartMs);
                q += FoliaMath.Clamp01((t - g.StartMs) / span);
            }

            float x;
            float y;
            if (q <= .5f)
            {
                x = _glyphs[0].CenterX;
                y = _glyphs[0].CenterY;
            }
            else if (q >= count - .5f)
            {
                x = _glyphs[count - 1].CenterX;
                y = _glyphs[count - 1].CenterY;
            }
            else
            {
                var index = q - .5f;
                var lo = (int)index;
                var hi = Math.Min(count - 1, lo + 1);
                var f = index - lo;
                x = FoliaMath.Lerp(_glyphs[lo].CenterX, _glyphs[hi].CenterX, f);
                y = FoliaMath.Lerp(_glyphs[lo].CenterY, _glyphs[hi].CenterY, f);
            }

            sx += x;
            sy += y;
        }

        return (sx / samples, sy / samples);
    }

    public void PaintBackdrop(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy)
    {
        if (!_hasText) return;
        var p = frame.Palette;
        var fade = enter * (1f - .55f * exit);
        if (fade <= .01f) return;
        var back = _light ? FoliaMath.Mix(p.Paper, p.Shade, .50f) : FoliaMath.Mix(p.Shade, p.Paper, .06f);
        Ellipse(canvas, _w * .5f, _centerY, MathF.Max(_blockWidth * .60f, _w * .30f) + _size * .50f,
            (_rowPitch + _size) * .78f + _size * .30f, back, (_light ? .62f : .66f) * fade);
        foreach (var row in _rows)
            Ellipse(canvas, _w * .5f, row.CenterY, row.Width * .60f + _size * .55f, _size * 1.02f, back,
                (_light ? .34f : .46f) * fade);
    }

    public void Paint(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy,
        float beat)
    {
        if (!_hasText) return;
        var p = frame.Palette;
        var dark = !_light;
        var ink = p.Ink;
        var lit = LumiereTone.Lit(p, _light);
        var hot = LumiereTone.Hot(p, _light);
        var deep = LumiereTone.Deep(p, _light);
        var pos = (float)frame.PositionMs;
        var fade = enter * (1f - .32f * exit);

        var states = new GlyphState[_glyphs.Length];
        for (var i = 0; i < _glyphs.Length; i++)
        {
            var g = _glyphs[i];
            var (hl, lift, _, scale) = FoliaLine.Sample(g.Shaped, pos);
            var reach = FoliaMath.Smooth(FoliaMath.Clamp01(hl));
            if (pos >= g.EndMs) reach = MathF.Max(reach, 1f);
            var wake = _reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((pos - g.EnterAt) / EnterSpanMs));
            var current = FoliaMath.Smooth(FoliaMath.Clamp01((pos - g.StartMs + 140f) / 280f)) *
                          (1f - FoliaMath.Smooth(FoliaMath.Clamp01((pos - g.EndMs) / 460f)));
            var flash = pos >= g.StartMs ? MathF.Exp(-(pos - g.StartMs) / 190f) : 0f;
            var after = pos >= g.EndMs ? MathF.Exp(-(pos - g.EndMs) / 400f) : 0f;
            var age = pos - g.StartMs;
            var spark = !_reduce && age > -50f && age < 700f
                ? FoliaMath.Clamp01((age + 50f) / 70f) * MathF.Exp(-MathF.Max(0f, age - 25f) / 235f)
                : 0f;
            var exitT = FoliaMath.Smooth(FoliaMath.Clamp01((exit * 1.28f - g.AllFrac * .28f) / .78f));
            var colorReach = FoliaMath.Smooth(FoliaMath.Clamp01(reach * 1.04f));
            var dy = _reduce
                ? 0f
                : (1f - wake) * _size * .17f - lift * _size * .55f +
                  colorReach * MathF.Sin(time * 1.22f + g.Phase) * _size * .016f +
                  exitT * (-.08f - g.Drift * .10f) * _size;
            var dx = _reduce ? 0f : exitT * (g.AllFrac - .5f) * _size * .13f;
            var sx = _reduce
                ? 1f
                : (.925f + .075f * wake) * (1f + (scale - 1f) * .8f) * (1f + .048f * flash * reach) *
                  (1f + .04f * exitT);
            var rot = _reduce
                ? 0f
                : g.Tilt * (.25f + .75f * colorReach) +
                  colorReach * 1.05f * MathF.Sin(time * .82f + g.Phase * 1.7f) - exitT * g.Tilt * 2.6f;
            states[i] = new GlyphState
            {
                Reach = reach, Wake = wake, Current = current, Flash = flash, After = after, Spark = spark,
                ExitT = exitT, Lift = lift, Scale = scale, Dx = dx, Dy = dy, Sx = sx, Rot = rot,
                ColorReach = colorReach, Alpha = wake * (1f - exitT) * FoliaMath.Lerp(.88f, 1f, colorReach),
                SparkAge = age
            };
        }

        // The tracking pool follows the syllable being sung like a follow-spot on the lyric.
        var (spotX, spotY) = TrackingSpot(pos);
        var spotPresence = FoliaMath.Smooth(FoliaMath.Clamp01((pos - _lineStart + 280f) / 440f)) *
                           (1f - FoliaMath.Smooth(FoliaMath.Clamp01((pos - _lineEnd + 60f) / 520f))) * fade;
        if (spotPresence > .012f)
        {
            var rx = _size * (2.3f + .22f * energy + .18f * beat);
            var ry = _size * (1.25f + .12f * energy);
            FoliaDraw.Radial(canvas, spotX, spotY, rx, lit,
                (.095f + .075f * energy) * spotPresence * (dark ? 1f : .50f), ry / rx);
            FoliaDraw.Radial(canvas, spotX, spotY, _size * .95f, hot,
                (.070f + .055f * energy) * spotPresence * (dark ? 1f : .38f), .62f);
        }

        // Layered bloom first: wide aura, medium halo, tight glow, all underneath the crisp glyphs.
        var bloomBlend = dark ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        var soft = FoliaMath.Mix(lit, hot, .45f);
        for (var i = 0; i < _glyphs.Length; i++)
        {
            var st = states[i];
            if (st.ExitT >= .98f || st.Wake <= .02f) continue;
            var amount = st.Reach * .12f + st.Current * .72f + st.Flash * .55f + st.After * .28f + energy * .06f;
            if (amount <= .015f) continue;
            var a = amount * (1f - st.ExitT) * FoliaMath.Lerp(.45f, 1f, st.Wake) * (dark ? 1f : .58f);
            if (a <= .008f) continue;
            var g = _glyphs[i];
            DrawBlurredGlyph(canvas, g, st, _size * .120f, deep, .24f * a, bloomBlend);
            DrawBlurredGlyph(canvas, g, st, _size * .052f, lit, .30f * a, bloomBlend);
            DrawBlurredGlyph(canvas, g, st, _size * .020f, soft, .32f * a, bloomBlend);
        }

        // Crisp glyphs on top of their own glow.
        var bandStart = _w * .5f - _blockWidth * .5f;
        var bandX = bandStart + (-.18f + FoliaMath.Fraction(time * .115f + .08f)) * (_blockWidth + _size * .8f);
        for (var i = 0; i < _glyphs.Length; i++)
        {
            var st = states[i];
            if (st.Alpha <= .012f) continue;
            var g = _glyphs[i];
            var color = FoliaMath.Mix(ink, lit, st.ColorReach);
            color = FoliaMath.Mix(color, hot, FoliaMath.Clamp01(st.Flash * .20f + st.Current * .10f) * st.ColorReach);
            var cx = g.CenterX + st.Dx;
            var cy = g.CenterY + st.Dy;
            using (var paint = new SKPaint
                   {
                       IsAntialias = true, Color = FoliaMath.WithAlpha(color, st.Alpha), BlendMode = SKBlendMode.SrcOver
                   })
            {
                canvas.Save();
                canvas.Translate(cx, cy);
                canvas.RotateDegrees(st.Rot);
                canvas.Scale(st.Sx, st.Sx);
                canvas.Translate(-cx, -cy);
                canvas.DrawText(g.Shaped.Text, g.X + st.Dx, g.Baseline + st.Dy, g.Shaped.Font, paint);
                canvas.Restore();
            }

            // 3D-ish sheen: a travelling glint across the lit glyphs plus a gentle per-glyph shimmer.
            if (!_reduce && st.Reach > .22f && st.Wake > .5f && st.ExitT < .6f)
            {
                var dist = (g.CenterX - bandX) / (_size * .95f);
                var sheen = MathF.Exp(-dist * dist);
                var shim = .5f + .5f * MathF.Sin(time * 1.65f + g.Phase * 2.3f);
                var sa = st.Reach * st.Wake * (1f - st.ExitT) * (.42f * sheen + .085f * shim) * (dark ? 1f : .55f);
                if (sa > .022f)
                    DrawSheen(canvas, g, st, FoliaMath.Mix(hot, FoliaMath.Lighten(lit, .55f), .5f), sa, bloomBlend);
            }
        }

        // Four-point sparkles where a glyph catches the light for the first time.
        if (!_reduce)
        {
            var sparkColor = FoliaMath.Mix(hot, SKColors.White, dark ? .35f : .08f);
            for (var i = 0; i < _glyphs.Length; i++)
            {
                var st = states[i];
                if (st.Spark <= .02f) continue;
                var g = _glyphs[i];
                var grow = FoliaMath.EaseOutCubic(FoliaMath.Clamp01(st.SparkAge / 320f));
                var sx = g.CenterX + st.Dx + _size * (.24f + .20f * g.Drift);
                var sy = g.CenterY + st.Dy - _size * (.34f + .12f * g.Drift);
                var arm = _size * (.105f + .085f * g.Drift) * (.42f + .78f * grow);
                var a = st.Spark * (.72f + .22f * energy) * fade * (dark ? 1f : .70f);
                DrawSparkle(canvas, sx, sy, arm, sparkColor, a, time * .9f + g.Phase, dark);
            }
        }
    }

    private static void DrawBlurredGlyph(SKCanvas canvas, in Glyph g, in GlyphState st, float sigma, SKColor color,
        float alpha, SKBlendMode blend)
    {
        if (alpha <= .004f) return;
        var cx = g.CenterX + st.Dx;
        var cy = g.CenterY + st.Dy;
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha), BlendMode = blend,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.35f, MathF.Min(sigma, 26f)))
        };
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(st.Rot);
        canvas.Scale(st.Sx, st.Sx);
        canvas.Translate(-cx, -cy);
        canvas.DrawText(g.Shaped.Text, g.X + st.Dx, g.Baseline + st.Dy, g.Shaped.Font, paint);
        canvas.Restore();
    }

    private static void DrawSheen(SKCanvas canvas, in Glyph g, in GlyphState st, SKColor color, float alpha,
        SKBlendMode blend)
    {
        var cx = g.CenterX + st.Dx;
        var cy = g.CenterY + st.Dy;
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha), BlendMode = blend,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.6f, st.Sx * 1.4f + 1.0f))
        };
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(st.Rot);
        canvas.Scale(st.Sx, st.Sx);
        canvas.Translate(-cx, -cy);
        canvas.DrawText(g.Shaped.Text, g.X + st.Dx, g.Baseline + st.Dy - 1.6f, g.Shaped.Font, paint);
        canvas.Restore();
    }

    private static void DrawSparkle(SKCanvas canvas, float x, float y, float arm, SKColor color, float alpha,
        float rotation, bool dark)
    {
        if (alpha <= .012f || arm <= .3f) return;
        var blend = dark ? SKBlendMode.Plus : SKBlendMode.SrcOver;
        FoliaDraw.Radial(canvas, x, y, arm * 4.2f, color, alpha * .42f);
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(rotation * 180f / MathF.PI);
        using var path = new SKPath();
        for (var i = 0; i < 8; i++)
        {
            var r = i % 2 == 0 ? arm : arm * .13f;
            var a = i * MathF.PI / 4f - MathF.PI / 2f;
            if (i == 0) path.MoveTo(MathF.Cos(a) * r, MathF.Sin(a) * r);
            else path.LineTo(MathF.Cos(a) * r, MathF.Sin(a) * r);
        }

        path.Close();
        using (var glow = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(color, alpha * .60f),
                   BlendMode = blend,
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1f, arm * .36f))
               })
        {
            canvas.DrawPath(path, glow);
        }

        using (var paint = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(color, alpha),
                   BlendMode = blend
               })
        {
            canvas.DrawPath(path, paint);
        }

        canvas.Restore();
    }

    public void PaintProgress(SKCanvas canvas, in FoliaFrame frame, float time, float enter, float exit, float energy)
    {
        if (_progressY <= 0f) return;
        var p = frame.Palette;
        var gold = LumiereTone.Lit(p, _light);
        var dark = !_light;
        var fade = (_reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01(((float)frame.ElapsedMs + 240f) / 560f))) *
                   (1f - .78f * exit);
        if (fade <= .01f) return;
        var width = _progressW;
        var x0 = (_w - width) * .5f;
        var y = _progressY;
        var progress = FoliaMath.Clamp01(frame.Progress);
        var lineW = MathF.Max(1.1f, _size * .011f);
        var pulse = _reduce ? 1f : .86f + .14f * MathF.Sin(time * 2.1f) + .18f * energy;

        FoliaDraw.Radial(canvas, _w * .5f, y, width * .62f, gold, (.055f + .04f * energy) * fade * (dark ? 1f : .45f), .045f);

        using (var track = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = lineW, StrokeCap = SKStrokeCap.Round
               })
        {
            track.Shader = SKShader.CreateLinearGradient(new SKPoint(x0, y), new SKPoint(x0 + width, y),
                [
                    FoliaMath.WithAlpha(p.InkSoft, 0f), FoliaMath.WithAlpha(p.InkSoft, .28f * fade),
                    FoliaMath.WithAlpha(p.InkSoft, .28f * fade), FoliaMath.WithAlpha(p.InkSoft, 0f)
                ], [0f, .10f, .90f, 1f], SKShaderTileMode.Clamp);
            canvas.DrawLine(x0, y, x0 + width, y, track);
        }

        // Syllable landmarks along the horizon line.
        var span = MathF.Max(1f, _lineEnd - _lineStart);
        foreach (var g in _glyphs)
        {
            var frac = FoliaMath.Clamp01((g.EndMs - _lineStart) / span);
            var tx = x0 + width * frac;
            FoliaDraw.Line(canvas, tx, y - 2.4f, tx, y + 2.4f, p.InkSoft, 1f, .25f * fade);
        }

        FoliaDraw.Line(canvas, x0, y - 3.4f, x0, y + 3.4f, p.InkSoft, 1.1f, .34f * fade);
        FoliaDraw.Line(canvas, x0 + width, y - 3.4f, x0 + width, y + 3.4f, p.InkSoft, 1.1f, .34f * fade);

        var filled = width * progress;
        if (filled > 1.5f)
        {
            var glowAlpha = (.74f + .20f * energy) * fade * pulse;
            using (var glow = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = lineW * 2.6f,
                       StrokeCap = SKStrokeCap.Round, Color = FoliaMath.WithAlpha(gold, glowAlpha * .55f),
                       MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.6f, lineW * 2.6f)),
                       BlendMode = dark ? SKBlendMode.Plus : SKBlendMode.SrcOver
                   })
            {
                canvas.DrawLine(x0, y, x0 + filled, y, glow);
            }

            using (var fill = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = lineW, StrokeCap = SKStrokeCap.Round,
                       BlendMode = dark ? SKBlendMode.Plus : SKBlendMode.SrcOver
                   })
            {
                fill.Shader = SKShader.CreateLinearGradient(new SKPoint(x0, y), new SKPoint(x0 + filled, y),
                    [
                        FoliaMath.WithAlpha(gold, (.25f + .25f * progress) * fade),
                        FoliaMath.WithAlpha(gold, .95f * fade), FoliaMath.WithAlpha(gold, .95f * fade)
                    ], [0f, .55f, 1f], SKShaderTileMode.Clamp);
                canvas.DrawLine(x0, y, x0 + filled, y, fill);
            }

            var hx = x0 + filled;
            FoliaDraw.Radial(canvas, hx, y, 12f + 4f * energy, gold, .34f * fade * pulse * (dark ? 1f : .5f));
            using var head = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Fill,
                Color = FoliaMath.WithAlpha(FoliaMath.Mix(gold, SKColors.White, dark ? .45f : .10f), .96f * fade)
            };
            var r = (_reduce ? 2.1f : 2.1f + .7f * energy) * MathF.Max(.8f, lineW * 1.5f);
            canvas.DrawCircle(hx, y, r, head);
            // Small diamond above the playhead.
            using var diamond = new SKPath();
            var d = r * 1.9f;
            diamond.MoveTo(hx, y - d);
            diamond.LineTo(hx + d * .62f, y);
            diamond.LineTo(hx, y + d);
            diamond.LineTo(hx - d * .62f, y);
            diamond.Close();
            using var dPaint = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Fill, Color = FoliaMath.WithAlpha(gold, .55f * fade)
            };
            canvas.DrawPath(diamond, dPaint);
        }

        ReadOnlySpan<float> ends = [x0, x0 + width];
        foreach (var x in ends)
        {
            FoliaDraw.SoftDot(canvas, x, y, MathF.Max(1.2f, lineW * 1.1f), p.InkSoft, .55f * fade);
        }
    }

    public void PaintAux(SKCanvas canvas, in FoliaFrame frame, float exit)
    {
        if (_auxFont is null && _romanFont is null) return;
        var p = frame.Palette;
        var fade = (_reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01(((float)frame.ElapsedMs + 280f) / 500f))) *
                   (1f - .62f * exit);
        if (fade <= .01f) return;

        if (_auxFont is not null && _auxText is not null)
        {
            var ls = _auxFont.Size * .022f;
            var tone = LumiereTone.AuxText(p, _light);
            using (var shadow = new SKPaint
                   {
                       IsAntialias = true,
                       Color = FoliaMath.WithAlpha(_light ? p.Paper : p.Shade, (_light ? .55f : .64f) * fade),
                       MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(2f, _auxSize * .22f))
                   })
            {
                _auxFont.Draw(canvas, _auxText, _auxX, _auxBaseline + _auxSize * .07f, shadow, ls);
            }

            using (var paint = new SKPaint
                   {
                       IsAntialias = true, Color = FoliaMath.WithAlpha(tone, (_light ? .94f : .90f) * fade)
                   })
            {
                _auxFont.Draw(canvas, _auxText, _auxX, _auxBaseline, paint, ls);
            }

            var y = _auxCy;
            var lineW = MathF.Min(_auxSize * 1.5f, 34f);
            var gap = _auxSize * .85f;
            var fa = fade * (_light ? .48f : .44f);
            FoliaDraw.Line(canvas, _auxX - gap, y, _auxX - gap - lineW, y, tone, 1f, fa);
            FoliaDraw.Line(canvas, _auxX + _auxW + gap, y, _auxX + _auxW + gap + lineW, y, tone, 1f, fa);
            FoliaDraw.SoftDot(canvas, _auxX - gap - lineW - 4.5f, y, 1.5f, tone, fa * 1.25f);
            FoliaDraw.SoftDot(canvas, _auxX + _auxW + gap + lineW + 4.5f, y, 1.5f, tone, fa * 1.25f);
        }

        if (_romanFont is not null && _romanText is not null)
        {
            var ls = _romanFont.Size * .055f;
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = FoliaMath.WithAlpha(LumiereTone.RomanText(p, _light), (_light ? .86f : .84f) * fade)
            };
            _romanFont.Draw(canvas, _romanText, _romanX, _romanBaseline, paint, ls);
        }
    }

    private static void Ellipse(SKCanvas canvas, float cx, float cy, float rx, float ry, SKColor color, float alpha)
    {
        if (alpha <= .004f || rx <= 0f || ry <= 0f) return;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(0, 0), 1f,
            [
                FoliaMath.WithAlpha(color, alpha), FoliaMath.WithAlpha(color, alpha * .72f),
                FoliaMath.WithAlpha(color, alpha * .34f), FoliaMath.WithAlpha(color, 0f)
            ], [0f, .42f, .76f, 1f], SKShaderTileMode.Clamp);
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(rx, ry);
        canvas.DrawCircle(0, 0, 1f, paint);
        canvas.Restore();
    }

    public void Dispose()
    {
        _font?.Dispose();
        _auxFont?.Dispose();
        _romanFont?.Dispose();
    }
}
