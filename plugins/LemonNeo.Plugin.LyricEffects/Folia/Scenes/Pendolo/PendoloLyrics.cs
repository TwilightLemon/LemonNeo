using Avalonia;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

internal sealed partial class PendoloArt
{
    private readonly record struct ActiveRow(PendoloRow Row, float Left, float CenterY);

    private sealed class AuxTrack
    {
        public FoliaText? Font;
        public IReadOnlyList<FoliaGlyph> Glyphs = [];
        public List<PendoloRow> Rows = [];
        public float Size;
        public float RowHeight;
        public float Top;
        public float Height => Rows.Count * RowHeight;
    }

    private sealed class RingLine
    {
        public int Index;
        public float Angle;
        public bool Below;
        public IReadOnlyList<FoliaGlyph> Glyphs = [];
        public List<PendoloRow> Rows = [];
        public IReadOnlyList<FoliaGlyph>? AuxGlyphs;
        public List<PendoloRow>? AuxRows;
        public float Height;
        public float Width;
    }

    private readonly List<ActiveRow> _activeRows = [];
    private FoliaText? _activeFont;
    private FoliaLine? _activeLine;
    private float _activeSize;
    private float _activeRowHeight;
    private float _activeTop;
    private float _activeHeight;
    private float _blockHeight;
    private Rect _hit;

    private AuxTrack? _roman;
    private AuxTrack? _trans;

    private FoliaText? _ringFont;
    private FoliaText? _ringAuxFont;
    private float _ringSize;
    private float _ringRowHeight;
    private float _ringAuxSize;
    private float _ringAuxRowHeight;
    private readonly List<RingLine> _ringLines = [];
    private RingLine? _stackPrev;
    private RingLine? _stackNext;

    public Rect Hit => _hit;

    private void BuildLyrics(in FoliaFrame frame)
    {
        var w = _layout.W;
        var h = _layout.H;
        var areaW = _layout.TextWidth;
        // The reference uses the theme's regular weight; a medium cut keeps the large active line crisp without turning heavy.
        const FontWeight weight = FontWeight.Medium;
        var hasAux = !string.IsNullOrWhiteSpace(frame.Translation) || !string.IsNullOrWhiteSpace(frame.Romanization);

        var size = _layout.Stacked
            ? MathF.Min(w * 0.094f, h * 0.074f)
            : MathF.Min(w * 0.061f, h * 0.094f);
        size = Math.Clamp(size, 22f, 106f);

        FoliaText? font = null;
        FoliaLine? line = null;
        List<PendoloRow> rows = [];
        var rowHeight = 0f;
        const int maxAttempts = 20;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            font = new FoliaText(_typeface, size, weight);
            line = FoliaLine.Create(frame.Source, font, letterSpacing: size * 0.042f, wordSpacing: size * 0.13f);
            rows = PendoloTextShaper.Wrap(line.Glyphs, areaW);
            rowHeight = size * 1.30f;
            var activeEst = rows.Count * rowHeight;
            var auxEst = EstimateAuxHeight(frame.Translation, frame.Romanization, size, areaW);
            var blockEst = activeEst + (auxEst > 0f ? size * 0.24f + auxEst : 0f);
            var fits = rows.Count <= _layout.MaxRows && blockEst <= _layout.MaxActiveHeight;
            if (fits || size <= 22f || attempt == maxAttempts - 1) break;
            font.Dispose();
            font = null;
            size = MathF.Max(21f, size * 0.925f);
        }

        _activeFont = font!;
        _activeLine = line!;
        _activeSize = size;
        _activeRowHeight = rowHeight;
        _activeRows.Clear();

        var activeHeight = rows.Count * rowHeight;
        var auxGap = hasAux ? size * 0.24f : 0f;
        _roman = BuildTrack(frame.Romanization, MathF.Max(11f, Math.Clamp(size * 0.36f, 13f, 27f) * 0.82f), areaW, 2);
        _trans = BuildTrack(frame.Translation, Math.Clamp(size * 0.36f, 13f, 27f), areaW, 2);
        var auxHeight = (_roman?.Height ?? 0f) + (_trans?.Height ?? 0f);
        var blockHeight = activeHeight + (auxHeight > 0f ? auxGap + auxHeight : 0f);

        var regionTop = _layout.Stacked ? h * 0.623f : h * 0.045f;
        var regionBottom = h * 0.974f;
        var top = _layout.TextCenterY - blockHeight * 0.5f;
        if (blockHeight <= regionBottom - regionTop)
        {
            top = Math.Clamp(top, regionTop, regionBottom - blockHeight);
        }
        else
        {
            top = MathF.Max(h * 0.03f, (h - blockHeight) * 0.5f);
        }

        _activeTop = top;
        _activeHeight = activeHeight;
        _blockHeight = blockHeight;

        var minLeft = float.MaxValue;
        var maxRight = float.MinValue;
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var left = _layout.Stacked ? _layout.TextLeft + (areaW - row.Width) * 0.5f : _layout.TextLeft;
            var centerY = top + r * rowHeight + rowHeight * 0.5f;
            _activeRows.Add(new ActiveRow(row, left, centerY));
            minLeft = MathF.Min(minLeft, left);
            maxRight = MathF.Max(maxRight, left + row.Width);
        }

        if (rows.Count == 0)
        {
            minLeft = _layout.TextLeft;
            maxRight = _layout.TextLeft + MathF.Min(areaW, 24f);
        }

        var cursor = top + activeHeight + (auxHeight > 0f ? auxGap : 0f);
        if (_roman != null)
        {
            _roman.Top = cursor;
            cursor += _roman.Height;
        }

        if (_trans != null)
        {
            _trans.Top = cursor;
        }

        var hitLeft = Math.Clamp(minLeft - size * 0.16f, 0f, w);
        var hitRight = Math.Clamp(maxRight + size * 0.16f, 0f, w);
        var hitTop = Math.Clamp(top - size * 0.10f, 0f, h);
        var hitBottom = Math.Clamp(top + activeHeight + size * 0.10f, 0f, h);
        _hit = new Rect(hitLeft, hitTop, MathF.Max(1f, hitRight - hitLeft), MathF.Max(1f, hitBottom - hitTop));

        BuildRing(frame, areaW);
    }

    private static float EstimateAuxHeight(string? translation, string? romanization, float activeSize, float areaW)
    {
        var auxSize = Math.Clamp(activeSize * 0.36f, 13f, 27f);
        var total = 0f;
        if (!string.IsNullOrWhiteSpace(romanization))
        {
            var s = MathF.Max(11f, auxSize * 0.82f);
            var rows = MathF.Max(1f, MathF.Ceiling(ApproxWidth(romanization, s) / MathF.Max(40f, areaW)));
            total += MathF.Min(rows, 3f) * s * 1.42f;
        }

        if (!string.IsNullOrWhiteSpace(translation))
        {
            var rows = MathF.Max(1f, MathF.Ceiling(ApproxWidth(translation, auxSize) / MathF.Max(40f, areaW)));
            total += MathF.Min(rows, 2f) * auxSize * 1.42f;
        }

        return total;
    }

    private static float ApproxWidth(string text, float size)
    {
        var total = 0f;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) total += size * 0.30f;
            else if (c > 0x2E7F) total += size * 1.02f;
            else total += size * 0.56f;
        }

        return total;
    }

    private AuxTrack? BuildTrack(string? text, float size, float areaW, int maxRows)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        size = MathF.Max(10f, size);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var font = new FoliaText(_typeface, size, FontWeight.Medium);
            var glyphs = font.Shape(text, size * 0.02f, size * 0.10f);
            var rows = PendoloTextShaper.Wrap(glyphs, areaW);
            if (rows.Count <= maxRows || size <= 10.5f || attempt == 7)
            {
                return new AuxTrack
                {
                    Font = font,
                    Glyphs = glyphs,
                    Rows = rows,
                    Size = size,
                    RowHeight = size * 1.42f
                };
            }

            font.Dispose();
            size *= 0.9f;
        }

        return null;
    }

    private static string? TranslationOf(LyricsLine line)
    {
        if (line.Translations is not { Count: > 0 } translations) return null;
        foreach (var value in translations.Values)
            if (!string.IsNullOrWhiteSpace(value)) return value;
        return null;
    }

    private void BuildRing(in FoliaFrame frame, float areaW)
    {
        _ringLines.Clear();
        _stackPrev = null;
        _stackNext = null;
        _ringFont?.Dispose();
        _ringAuxFont?.Dispose();
        _ringFont = null;
        _ringAuxFont = null;

        var lines = frame.Source.Lines;
        var count = lines.Count;
        var index = frame.Index;
        var ns = Math.Clamp(_activeSize * 0.60f, 18f, 56f);
        var rowHeight = ns * 1.26f;
        var auxSize = Math.Clamp(ns * 0.52f, 11f, 23f);
        _ringSize = ns;
        _ringRowHeight = rowHeight;
        _ringAuxSize = auxSize;
        _ringAuxRowHeight = auxSize * 1.42f;
        _ringFont = new FoliaText(_typeface, ns, FontWeight.Normal);
        _ringAuxFont = new FoliaText(_typeface, auxSize, FontWeight.Normal);

        if (_layout.Stacked)
        {
            _stackPrev = BuildStackLine(frame, index - 1, ns, rowHeight);
            _stackNext = BuildStackLine(frame, index + 1, ns, rowHeight);
            return;
        }

        var anchorNear = _layout.CenterX + _layout.LyricRadius * 0.94f;
        var avail = MathF.Min(areaW * 1.14f, _layout.W - anchorNear - _layout.W * 0.035f);
        avail = MathF.Max(avail, areaW * 0.72f);

        var prev = new List<RingLine>();
        for (var k = index - 1; k >= Math.Max(0, index - 5); k--)
        {
            var item = BuildRingLine(frame, k, ns, rowHeight, auxSize, avail, below: false, aux: index - k <= 2);
            if (item != null) prev.Add(item);
        }

        var next = new List<RingLine>();
        for (var k = index + 1; k <= Math.Min(count - 1, index + 5); k++)
        {
            var item = BuildRingLine(frame, k, ns, rowHeight, auxSize, avail, below: true, aux: k - index <= 2);
            if (item != null) next.Add(item);
        }

        var gap = MathF.Max(11f, _activeSize * 0.26f);
        const float minStep = 0.17f;
        float Step(float ha, float hb)
        {
            var chord = 0.5f * ha + 0.5f * hb + gap;
            var ratio = Math.Clamp(chord / (2f * _layout.LyricRadius), 0f, 0.90f);
            return MathF.Max(minStep, 2f * MathF.Asin(ratio));
        }

        var activeTotal = _blockHeight;
        var angle = 0f;
        var lastHeight = activeTotal;
        foreach (var item in prev)
        {
            angle -= Step(lastHeight, item.Height);
            item.Angle = angle;
            lastHeight = item.Height;
        }

        angle = 0f;
        lastHeight = activeTotal;
        foreach (var item in next)
        {
            angle += Step(lastHeight, item.Height);
            item.Angle = angle;
            lastHeight = item.Height;
        }

        _ringLines.AddRange(prev);
        _ringLines.AddRange(next);
        _ringLines.Sort((a, b) => MathF.Abs(b.Angle).CompareTo(MathF.Abs(a.Angle)));
    }

    private RingLine? BuildRingLine(in FoliaFrame frame, int k, float ns, float rowHeight, float auxSize, float avail, bool below,
        bool aux)
    {
        var line = frame.Source.Lines[k];
        if (string.IsNullOrWhiteSpace(line.Text)) return null;
        var glyphs = _ringFont!.Shape(line.Text, ns * 0.036f, ns * 0.12f);
        var rows = PendoloTextShaper.Wrap(glyphs, avail);
        if (rows.Count > 3) rows.RemoveRange(3, rows.Count - 3);
        var item = new RingLine
        {
            Index = k,
            Below = below,
            Glyphs = glyphs,
            Rows = rows,
            Height = rows.Count * rowHeight,
            Width = rows.Count > 0 ? rows.Max(r => r.Width) : 0f
        };

        if (aux)
        {
            var translation = TranslationOf(line);
            if (!string.IsNullOrWhiteSpace(translation))
            {
                var ag = _ringAuxFont!.Shape(translation, auxSize * 0.025f, auxSize * 0.10f);
                if (ag.Count > 0)
                {
                    var width = ag[^1].X + ag[^1].Advance;
                    if (width <= avail * 1.02f)
                    {
                        item.AuxGlyphs = ag;
                        item.AuxRows = [new PendoloRow(0, ag.Count, width)];
                        item.Height += auxSize * 1.42f;
                        item.Width = MathF.Max(item.Width, width);
                    }
                }
            }
        }

        return item;
    }

    private RingLine? BuildStackLine(in FoliaFrame frame, int k, float ns, float rowHeight)
    {
        if (k < 0 || k >= frame.Source.Lines.Count) return null;
        var line = frame.Source.Lines[k];
        if (string.IsNullOrWhiteSpace(line.Text)) return null;
        var glyphs = _ringFont!.Shape(line.Text, ns * 0.036f, ns * 0.12f);
        var rows = PendoloTextShaper.Wrap(glyphs, _layout.TextWidth);
        if (rows.Count > 2) rows.RemoveRange(2, rows.Count - 2);
        return new RingLine
        {
            Index = k,
            Glyphs = glyphs,
            Rows = rows,
            Height = rows.Count * rowHeight,
            Width = rows.Count > 0 ? rows.Max(r => r.Width) : 0f
        };
    }

    // ---------------------------------------------------------------- painting

    private void PaintLyrics(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        FoliaDecor.TextBackdrop(canvas, frame,
            (_layout.TextLeft + _layout.TextRight) * 0.5f + motion.TextDriftX * 0.6f,
            _activeTop + _activeHeight * 0.5f + motion.TextDriftY * 0.6f,
            MathF.Max(_layout.TextWidth * 0.70f, 170f),
            MathF.Max(_activeHeight * 0.88f + _activeSize * 0.9f, 96f),
            frame.Light ? 0.36f : 0.58f);

        if (_layout.Stacked) PaintStackNeighbours(canvas, frame, beat, motion);
        else PaintRingNeighbours(canvas, frame, beat, motion);

        PaintActive(canvas, frame, beat, motion);
        PaintAuxTrack(canvas, frame, _roman, motion, roman: true);
        PaintAuxTrack(canvas, frame, _trans, motion, roman: false);
    }

    private static (float X, float Y) CurvePoint(float ax, float ay, float phi0, float kappa, float s)
    {
        if (MathF.Abs(kappa) < 1e-6f) return (ax + s * MathF.Cos(phi0), ay + s * MathF.Sin(phi0));
        var phi = phi0 + kappa * s;
        return (ax + (MathF.Sin(phi) - MathF.Sin(phi0)) / kappa, ay + (-MathF.Cos(phi) + MathF.Cos(phi0)) / kappa);
    }

    private void PaintRingNeighbours(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var palette = frame.Palette;
        var cx = _layout.CenterX;
        var cy = _layout.CenterY;
        var lyric = _layout.LyricRadius;
        var ns = _ringSize;
        var rowHeight = _ringRowHeight;
        var auxSize = _ringAuxSize;
        var auxRowHeight = _ringAuxRowHeight;
        // Neighbours are already on the wheel when a line starts (the wheel ratchets them in); only a whisper of fade-in.
        var enter = frame.ReduceMotion ? 1f : FoliaMath.Lerp(0.86f, 1f, FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs / 240d))));
        var fade = frame.ReduceMotion ? 1f : 1f - frame.Exit * 0.86f;
        if (fade <= 0.012f) return;
        var unsungTone = PendoloInk.UnsungTone(palette);
        var hot = PendoloInk.Hot(palette);
        var radius = lyric * (1f + beat.Push(lyric + ns * 0.7f));
        var light = beat.Light(lyric + ns * 0.7f);
        var driftX = motion.TextDriftX;
        var driftY = motion.TextDriftY;

        foreach (var line in _ringLines)
        {
            var angle = line.Angle + motion.WheelShift;
            var absAngle = MathF.Abs(angle);
            var edge = FoliaMath.Clamp01((1.10f - absAngle) / 0.22f);
            if (edge <= 0.01f) continue;

            var ax = cx + radius * MathF.Cos(angle) + driftX;
            var ay = cy + radius * MathF.Sin(angle) + driftY;
            var distance = MathF.Abs(line.Index - frame.Index);
            var baseAlpha = MathF.Max(0.13f, MathF.Pow(MathF.Max(0f, MathF.Cos(angle * 0.75f)), 2.5f) * MathF.Max(0.34f, 1f - distance * 0.15f));
            baseAlpha *= edge * enter * fade;
            if (baseAlpha <= 0.012f) continue;

            var lit = FoliaMath.Clamp01(light);
            var alpha = MathF.Min(1f, baseAlpha * (palette.Light ? 0.90f : 0.82f) * (1f + lit * 0.35f));
            var tone = FoliaMath.Mix(unsungTone, hot, lit * 0.55f);

            var sign = angle >= 0f ? 1f : -1f;
            var phi0 = angle * 0.27f;
            var kappa = sign * 0.21f / MathF.Max(1f, radius);
            var extentS = line.Width + ns * 0.35f;
            var (endX, endY) = CurvePoint(ax, ay, phi0, kappa, extentS);
            var minX = MathF.Min(ax, endX) - ns * 0.75f;
            var maxX = MathF.Max(ax, endX) + ns * 0.75f;
            var minY = MathF.Min(ay, endY) - rowHeight * 1.05f;
            var maxY = MathF.Max(ay, endY) + line.Height + rowHeight * 0.55f;
            if (minX < 2f || maxX > _layout.W - 2f || minY < 2f || maxY > _layout.H - 2f) continue;

            using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(tone, alpha) };
            using var auxPaint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(tone, alpha * 0.62f) };
            var baseline = _ringFont!.BaselineAt(0f);
            var sCursor = 0f;
            for (var r = 0; r < line.Rows.Count; r++)
            {
                var row = line.Rows[r];
                if (row.End <= row.Start) continue;
                var normal = r * rowHeight;
                var originX = line.Glyphs[row.Start].X;
                for (var g = row.Start; g < row.End; g++)
                {
                    var glyph = line.Glyphs[g];
                    if (glyph.IsSpace) continue;
                    var s = sCursor + (glyph.X + glyph.Advance * 0.5f - originX);
                    var phi = phi0 + kappa * s;
                    var (px, py) = CurvePoint(ax, ay, phi0, kappa, s);
                    var gx = px - MathF.Sin(phi) * normal;
                    var gy = py + MathF.Cos(phi) * normal;
                    canvas.Save();
                    canvas.Translate(gx, gy);
                    canvas.RotateRadians(phi);
                    canvas.DrawText(glyph.Text, -glyph.Advance * 0.5f, baseline, glyph.Font, paint);
                    canvas.Restore();
                }

                sCursor += row.Width + ns * 0.42f;
            }

            if (line.AuxGlyphs is { Count: > 0 } auxGlyphs && line.AuxRows is { Count: > 0 } auxRows)
            {
                var auxBaseline = _ringAuxFont!.BaselineAt(0f);
                var auxCursor = 0f;
                var auxNormalStart = line.Rows.Count * rowHeight + auxSize * 0.28f;
                for (var r = 0; r < auxRows.Count; r++)
                {
                    var row = auxRows[r];
                    if (row.End <= row.Start) continue;
                    var normal = auxNormalStart + r * auxRowHeight + auxRowHeight * 0.45f;
                    var originX = auxGlyphs[row.Start].X;
                    for (var g = row.Start; g < row.End; g++)
                    {
                        var glyph = auxGlyphs[g];
                        if (glyph.IsSpace) continue;
                        var s = auxCursor + (glyph.X + glyph.Advance * 0.5f - originX);
                        var phi = phi0 + kappa * s;
                        var (px, py) = CurvePoint(ax, ay, phi0, kappa, s);
                        var gx = px - MathF.Sin(phi) * normal;
                        var gy = py + MathF.Cos(phi) * normal;
                        canvas.Save();
                        canvas.Translate(gx, gy);
                        canvas.RotateRadians(phi);
                        canvas.DrawText(glyph.Text, -glyph.Advance * 0.5f, auxBaseline, glyph.Font, auxPaint);
                        canvas.Restore();
                    }

                    auxCursor += row.Width + auxSize * 0.4f;
                }
            }
        }
    }

    private void PaintStackNeighbours(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        var palette = frame.Palette;
        var enter = frame.ReduceMotion ? 1f : FoliaMath.Lerp(0.82f, 1f, FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs / 240d))));
        var fade = frame.ReduceMotion ? 1f : 1f - frame.Exit * 0.85f;
        if (enter * fade <= 0.012f) return;
        var gap = _activeSize * 0.46f;
        var unsungTone = PendoloInk.UnsungTone(palette);
        var hot = PendoloInk.Hot(palette);
        DrawStackLine(canvas, frame, beat, motion, _stackPrev, _activeTop - gap, alignBottom: true, enter * fade,
            unsungTone, hot);
        DrawStackLine(canvas, frame, beat, motion, _stackNext, _activeTop + _blockHeight + gap, alignBottom: false,
            enter * fade, unsungTone, hot);
    }

    private void DrawStackLine(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion,
        RingLine? line, float anchorY, bool alignBottom, float visibility, SKColor unsungTone, SKColor hot)
    {
        if (line is null || _ringFont is null || line.Rows.Count == 0) return;
        var height = line.Height;
        var top = alignBottom ? anchorY - height : anchorY;
        if (top < _layout.H * 0.028f || top + height > _layout.H * 0.974f) return;
        var distance = MathF.Abs(line.Index - frame.Index);
        var light = beat.Light(_layout.LyricRadius + _ringSize * 0.6f);
        var alpha = MathF.Min(1f, MathF.Max(0.2f, 0.82f - distance * 0.16f) * 0.86f * visibility * (1f + light * 0.3f));
        var tone = FoliaMath.Mix(unsungTone, hot, light * 0.45f);
        using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(tone, alpha) };
        var baselineOffset = _ringFont.BaselineAt(0f);
        for (var r = 0; r < line.Rows.Count; r++)
        {
            var row = line.Rows[r];
            if (row.End <= row.Start) continue;
            var left = _layout.TextLeft + (_layout.TextWidth - row.Width) * 0.5f + motion.TextDriftX;
            var centerY = top + r * _ringRowHeight + _ringRowHeight * 0.5f + motion.TextDriftY;
            var originX = line.Glyphs[row.Start].X;
            for (var g = row.Start; g < row.End; g++)
            {
                var glyph = line.Glyphs[g];
                if (glyph.IsSpace) continue;
                var x = left + glyph.X - originX;
                canvas.DrawText(glyph.Text, x, centerY + baselineOffset, glyph.Font, paint);
            }
        }
    }

    private void PaintActive(SKCanvas canvas, in FoliaFrame frame, in PendoloBeat beat, in PendoloMotion motion)
    {
        if (_activeFont is null || _activeLine is null) return;
        var palette = frame.Palette;
        var glyphs = _activeLine.Glyphs;
        var position = frame.PositionMs;
        var reduce = frame.ReduceMotion;
        var size = _activeSize;
        var enter = reduce ? 1f : frame.Enter;
        var exit = reduce ? 0f : frame.Exit;
        var fade = 1f - exit * 0.28f;
        var energy = beat.Energy;
        var unsung = PendoloInk.Unsung(palette);
        var sung = PendoloInk.Sung(palette);
        var glowColor = PendoloInk.Glow(palette);
        var hot = PendoloInk.Hot(palette);
        var shadowAlpha = (palette.Light ? 0.40f : 0.68f) * fade;
        var easedEnter = FoliaMath.EaseOutCubic(enter);
        // Keep the line readable from its first frame (t = line start); the entrance is only a short glide.
        var shiftX = reduce ? 0f : (1f - easedEnter) * size * 0.11f;
        var shiftY = reduce ? 0f : (1f - easedEnter) * size * 0.07f;
        var textAlpha = fade * (reduce ? 1f : FoliaMath.Lerp(0.84f, 1f, easedEnter));
        var liftScale = reduce ? 0f : 1f;

        using var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Color = PendoloInk.Shadow(palette, shadowAlpha),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.2f, size * 0.13f))
        };
        using var basePaint = new SKPaint { IsAntialias = true };
        using var warmPaint = new SKPaint { IsAntialias = true };
        using var glowPaint = new SKPaint { IsAntialias = true };
        using var tightPaint = new SKPaint { IsAntialias = true };

        canvas.Save();
        canvas.Translate(motion.TextDriftX + shiftX, motion.TextDriftY + shiftY);
        var baselineShift = _activeFont.BaselineAt(0f);
        foreach (var activeRow in _activeRows)
        {
            var row = activeRow.Row;
            if (row.End <= row.Start) continue;
            var originX = glyphs[row.Start].X;
            var rowX = activeRow.Left - originX;
            var baseline = activeRow.CenterY + baselineShift;
            for (var g = row.Start; g < row.End; g++)
            {
                var glyph = glyphs[g];
                if (glyph.IsSpace) continue;
                var sample = FoliaLine.Sample(glyph, position);
                var highlight = FoliaMath.Clamp01(sample.Highlight);
                var lift = reduce ? 0f : sample.Lift;
                var glow = reduce ? MathF.Min(sample.Glow, 0.30f) : sample.Glow;
                var scale = reduce ? 1f : 1f + (sample.Scale - 1f) * 0.55f + energy * 0.012f;
                var gx = rowX + glyph.X;
                var gy = baseline - lift * size * 0.86f * liftScale;
                var cx = gx + glyph.Advance * 0.5f;
                var transformed = MathF.Abs(scale - 1f) > 0.002f || lift > 0.001f;

                if (transformed)
                {
                    canvas.Save();
                    canvas.Translate(cx, gy);
                    canvas.Scale(scale, scale);
                    canvas.Translate(-cx, -gy);
                }

                // Soft shadow keeps the active line legible over artwork and glow.
                canvas.DrawText(glyph.Text, gx + size * 0.018f, gy + size * 0.040f, glyph.Font, shadowPaint);

                basePaint.Color = PendoloDraw.Alpha(unsung, textAlpha);
                canvas.DrawText(glyph.Text, gx, gy, glyph.Font, basePaint);

                if (highlight > 0.004f)
                {
                    var glowStrength = FoliaMath.Clamp01(glow * 1.15f + highlight * 0.42f);
                    glowPaint.Color = PendoloDraw.Alpha(glowColor, (0.20f + 0.34f * glow + 0.13f * highlight) * textAlpha * (palette.Light ? 0.62f : 1f));
                    glowPaint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.5f, size * (0.17f + 0.11f * glow)));
                    canvas.DrawText(glyph.Text, gx, gy, glyph.Font, glowPaint);

                    tightPaint.Color = PendoloDraw.Alpha(hot, (0.10f + 0.16f * glowStrength) * highlight * textAlpha * (palette.Light ? 0.5f : 1f));
                    tightPaint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.8f, size * 0.055f));
                    canvas.DrawText(glyph.Text, gx, gy, glyph.Font, tightPaint);

                    var lit = FoliaMath.Mix(sung, hot, 0.22f + 0.46f * glow);
                    warmPaint.Color = PendoloDraw.Alpha(lit, textAlpha);
                    if (highlight >= 0.995f)
                    {
                        canvas.DrawText(glyph.Text, gx, gy, glyph.Font, warmPaint);
                    }
                    else
                    {
                        // Karaoke sweep: clip the lit glyph at the syllable's sung fraction.
                        canvas.Save();
                        canvas.ClipRect(new SKRect(gx - size * 0.10f, gy - size * 1.32f, gx + glyph.Advance * highlight + size * 0.04f,
                            gy + size * 0.42f));
                        canvas.DrawText(glyph.Text, gx, gy, glyph.Font, warmPaint);
                        canvas.Restore();

                        // A small glint rides the leading edge of the sweep.
                        var edgeX = gx + glyph.Advance * highlight;
                        var glint = MathF.Min(1f, highlight * 5f) * MathF.Min(1f, (1f - highlight) * 7f + 0.35f);
                        FoliaDraw.Radial(canvas, edgeX, gy - size * 0.30f, size * 0.62f, hot, 0.20f * glint * textAlpha, 1f);
                        FoliaDraw.SoftDot(canvas, edgeX, gy - size * 0.30f, MathF.Max(1.2f, size * 0.038f), hot, 0.72f * glint * textAlpha);
                    }
                }

                if (transformed) canvas.Restore();
            }
        }

        canvas.Restore();
    }

    private void PaintAuxTrack(SKCanvas canvas, in FoliaFrame frame, AuxTrack? track, in PendoloMotion motion, bool roman)
    {
        if (track is null || track.Font is null || track.Rows.Count == 0) return;
        var palette = frame.Palette;
        var reduce = frame.ReduceMotion;
        var fade = reduce
            ? 1f
            : FoliaMath.Lerp(0.82f, 1f, FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs / 260d))));
        fade *= 1f - (reduce ? 0f : frame.Exit * 0.72f);
        if (fade <= 0.012f) return;

        var font = track.Font;
        var glyphs = track.Glyphs;
        var color = roman
            ? FoliaMath.Mix(palette.Accent, palette.Gold, 0.42f)
            : FoliaMath.Mix(palette.InkSoft, palette.Ink, 0.58f);
        var alpha = (roman ? 0.86f : 0.84f) * fade;
        using var shadow = new SKPaint
        {
            IsAntialias = true,
            Color = PendoloInk.Shadow(palette, (palette.Light ? 0.28f : 0.52f) * fade),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1f, track.Size * 0.16f))
        };
        using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(color, alpha) };
        var baselineShift = font.BaselineAt(0f);
        var driftX = motion.TextDriftX * 0.8f;
        var driftY = motion.TextDriftY * 0.8f + (reduce ? 0f : (1f - fade) * track.Size * 0.6f);
        for (var r = 0; r < track.Rows.Count; r++)
        {
            var row = track.Rows[r];
            if (row.End <= row.Start) continue;
            var rowX = _layout.Stacked ? _layout.TextLeft + (_layout.TextWidth - row.Width) * 0.5f : _layout.TextLeft + 1f;
            var originX = glyphs[row.Start].X;
            var baseline = track.Top + r * track.RowHeight + track.RowHeight * 0.5f + baselineShift + driftY;
            for (var g = row.Start; g < row.End; g++)
            {
                var glyph = glyphs[g];
                if (glyph.IsSpace) continue;
                var x = rowX + glyph.X - originX + driftX;
                canvas.DrawText(glyph.Text, x + 1f, baseline + 1.4f, glyph.Font, shadow);
                canvas.DrawText(glyph.Text, x, baseline, glyph.Font, paint);
            }
        }
    }
}
