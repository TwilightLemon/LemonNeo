using System.Text;
using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tilt;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 倾诉 / Tilt. The active lyric is split into one to four rows along natural phrase boundaries; each line keeps a
/// heavy sans display row (white / theme ink) and, with seeded probability, one lighter serif-italic "tilt" row in
/// the theme accent whose glyphs alternate up and down. Rows are revealed sequentially on their sung start times,
/// every glyph then wakes with its own karaoke highlight, pulse swell, lift and glow. Steam curls rise and dissolve
/// above the first row; pale geometric shapes, cloud doodles, a memory of the previous line, a warm halo, sparkles,
/// a progress hairline and gentle breathing / rocking complete the stage, with audio bass and beat driving amplitude.
/// </summary>
internal sealed class TiltScene : IFoliaScene
{
    private TiltArt? _art;
    private TiltKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = new TiltKey(frame.Index, frame.Text, frame.Typeface.FontFamily.Name, (int)frame.Typeface.Weight,
            (int)frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H), frame.Immersive,
            frame.Translation, frame.Romanization, frame.Seed);
        if (_art is null || key != _key)
        {
            _art = new TiltArt(frame);
            _key = key;
        }

        _art.RegisterTargets(targets);
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
    }

    private readonly record struct TiltKey(int Index, string Text, string Font, int Weight, int Slant, int Width,
        int Height, bool Immersive, string? Translation, string? Romanization, int Seed);

    private sealed class TiltRow
    {
        public required TiltSegment Segment { get; init; }
        public required FoliaText Font { get; init; }
        public required IReadOnlyList<FoliaGlyph> Glyphs { get; init; }
        public required float Size { get; init; }
        public required float OriginX { get; init; }
        public required float VisualWidth { get; init; }
        public required float CenterY { get; init; }
        public required float Baseline { get; init; }
        public required float BaseRot { get; init; }
        public required float Phase { get; init; }
        public required double StartMs { get; init; }
        public required double EndMs { get; init; }
        public bool IsTilt => Segment.IsTilt;
    }

    private struct GlyphState
    {
        public bool Visible;
        public float X;
        public float Y;
        public float Advance;
        public float Scale;
        public float CharIn;
        public float Reach;
        public float Pulse;
        public float Glow;
    }

    private sealed class TiltArt : FoliaArt
    {
        private const float NormalTrackingEm = .075f;
        private const float TiltTrackingEm = .138f;
        private const float TiltSkew = .19f;
        private const float NormalRowEm = 1.16f;
        private const float TiltRowEm = 1.16f + 1f / 3f;
        private const float RowGapEm = .13f;
        private const float TiltOffsetEm = 1f / 6f;
        private const float AuxTrackingEm = .022f;
        private const float RomanTrackingEm = .045f;
        // Rows start fading in shortly before their first sung glyph, so the row is already on stage when its word lands.
        private const double RevealLeadMs = 320d;

        private static readonly string[] SerifFamilies =
            ["Noto Serif SC", "Noto Serif JP", "Source Han Serif SC", "Source Han Serif CN", "Songti SC", "STSong", "SimSun"];

        private readonly int _index;
        private readonly int _lineSeed;
        private readonly float _blockBaseRot;
        private readonly bool _hasAux;
        private readonly float _size;
        private readonly float _centerX;
        private readonly float _centerY;
        private readonly float _totalHeight;
        private readonly float _blockWidth;
        private readonly float _progressY;
        private readonly float _progressWidth;
        private readonly TiltComposition _composition;
        private readonly List<TiltRow> _rows;
        private readonly FoliaText _normalFont;
        private readonly FoliaText? _shortFont;
        private readonly FoliaText? _tiltFont;
        private readonly FoliaLine _line;
        private readonly string? _translation;
        private readonly string? _romanization;
        private readonly FoliaText? _auxFont;
        private readonly FoliaText? _romanFont;
        private readonly float _auxSize;
        private readonly float _auxY;
        private readonly float _romanY;
        private readonly FoliaText? _ghostFont;
        private readonly IReadOnlyList<FoliaGlyph>? _ghostGlyphs;
        private readonly float _ghostWidth;
        private readonly Rect _hit;

        public TiltArt(in FoliaFrame frame)
        {
            _index = frame.Index;
            _hasAux = !string.IsNullOrWhiteSpace(frame.Translation) || !string.IsNullOrWhiteSpace(frame.Romanization);
            _translation = string.IsNullOrWhiteSpace(frame.Translation) ? null : frame.Translation.Trim();
            _romanization = string.IsNullOrWhiteSpace(frame.Romanization) ? null : frame.Romanization.Trim();
            _centerX = frame.W * .5f;

            var topLimit = frame.H * .10f;
            var bottomLimit = frame.H * (_hasAux ? .81f : .90f);
            _centerY = (topLimit + bottomLimit) * .5f;
            var availableWidth = frame.W * (frame.Immersive ? .84f : .82f);
            var budgetHeight = bottomLimit - topLimit;
            var baseSize = Math.Clamp(MathF.Min(frame.W * .08f, frame.H * .132f), 38f, 108f);

            var text = frame.Source.Line.Text;
            var trimmed = text.Trim();
            var normalFamily = frame.Typeface.FontFamily.Name;
            if (string.IsNullOrWhiteSpace(normalFamily)) normalFamily = "Microsoft YaHei";
            const FontWeight normalWeight = FontWeight.Bold;
            var (tiltFamily, tiltWeight) = ResolveTiltFace(frame, trimmed);
            var normalFace = new Typeface(new FontFamily(normalFamily), FontStyle.Normal, normalWeight);
            var tiltFace = new Typeface(new FontFamily(tiltFamily), FontStyle.Normal, tiltWeight);

            var lineStartMs = (double)(frame.Source.Line.EffectiveStartTimeMs ?? frame.Source.LineStartTimeMs ?? frame.PositionMs);
            _lineSeed = TiltLayout.LineSeed(frame, lineStartMs, frame.Index);
            _blockBaseRot = (FoliaMath.Hash(_lineSeed, 51) - .5f) * 2.2f;

            // Phase 1: measure every row at the un-scaled base size. Advances, tracking and row heights are linear in
            // the font size, so one measuring pass yields the exact fit scale used by the final fonts below.
            var segments = Array.Empty<TiltSegment>();
            var size = baseSize;
            var gap = baseSize * RowGapEm;
            var totalHeight = 0f;
            var blockWidth = 0f;
            {
                var measureNormal = new FoliaText(normalFace, baseSize, normalWeight);
                var measureShort = new FoliaText(normalFace, baseSize * TiltLayout.ShortLastBoost, normalWeight);
                var measureTilt = new FoliaText(tiltFace, baseSize, tiltWeight);
                try
                {
                    var probe = FoliaLine.Create(frame.Source, measureNormal, 0);
                    var wordStarts = new HashSet<int>();
                    foreach (var word in probe.Words)
                    {
                        if (word.FirstGlyph >= 0 && word.FirstGlyph < probe.Glyphs.Count)
                            wordStarts.Add(probe.Glyphs[word.FirstGlyph].Start);
                    }

                    segments = TiltLayout.Compose(text, _lineSeed, wordStarts);
                    var widths = new float[segments.Length];
                    var widest = MeasureRows(segments, measureNormal, measureShort, measureTilt, widths);
                    var maxOverflow = availableWidth > 1f ? widest / availableWidth : 0f;

                    // Reflow overflowing rows: the longer the line, the more rows it asks for (capped at four), with
                    // the tilt row re-rolled the way folia's resplit rolls lineSeed 300/301.
                    var guard = 0;
                    while (segments.Length > 0 && segments.Length < 4 && maxOverflow >= TiltLayout.ResplitThreshold && guard++ < 3)
                    {
                        var fullWidth = measureNormal.Measure(trimmed, baseSize * NormalTrackingEm);
                        var targetWidth = MathF.Max(1f, availableWidth * (TiltLayout.ResplitThreshold - .15f));
                        var target = Math.Min(4, Math.Max(segments.Length + 1, (int)MathF.Ceiling(fullWidth / targetWidth)));
                        if (target <= segments.Length) break;
                        var next = TiltLayout.Compose(text, _lineSeed, wordStarts, target, resplit: true);
                        if (next.Length <= segments.Length) break;
                        segments = next;
                        widths = new float[segments.Length];
                        widest = MeasureRows(segments, measureNormal, measureShort, measureTilt, widths);
                        maxOverflow = availableWidth > 1f ? widest / availableWidth : 0f;
                    }

                    blockWidth = widest;

                    var baseHeight = 0f;
                    for (var i = 0; i < segments.Length; i++)
                        baseHeight += RowHeightAtBase(segments[i], baseSize);
                    baseHeight += baseSize * RowGapEm * Math.Max(0, segments.Length - 1);

                    var scale = 1f;
                    if (segments.Length > 0)
                    {
                        var widthFit = widest > 1f ? availableWidth / widest : 1f;
                        var heightFit = baseHeight > 1f ? budgetHeight / baseHeight : 1f;
                        scale = MathF.Min(1f, MathF.Min(widthFit, heightFit));
                    }

                    size = baseSize * scale;
                    gap = size * RowGapEm;
                    totalHeight = baseHeight * scale;
                }
                finally
                {
                    measureNormal.Dispose();
                    measureShort.Dispose();
                    measureTilt.Dispose();
                }
            }

            _size = size;
            _totalHeight = totalHeight;
            _blockWidth = blockWidth;

            // Phase 2: final fonts and shaped rows at the fitted size.
            _normalFont = new FoliaText(normalFace, size, normalWeight);
            _shortFont = segments.Any(s => s.IsShortLastLine)
                ? new FoliaText(normalFace, size * TiltLayout.ShortLastBoost, normalWeight)
                : null;
            _tiltFont = segments.Any(s => s.IsTilt) ? new FoliaText(tiltFace, size, tiltWeight) : null;
            _line = FoliaLine.Create(frame.Source, _normalFont, 0);

            var timings = new Dictionary<int, LyricAnimationTiming>(_line.Glyphs.Count);
            foreach (var glyph in _line.Glyphs)
                if (glyph.Timing is { } timing)
                    timings[glyph.Start] = timing;

            var rows = new List<TiltRow>(segments.Length);
            var rowHeights = new float[segments.Length];
            for (var i = 0; i < segments.Length; i++)
            {
                var seg = segments[i];
                var rowSize = seg.IsShortLastLine ? size * TiltLayout.ShortLastBoost : size;
                rowHeights[i] = rowSize * (seg.IsTilt ? TiltRowEm : NormalRowEm);
            }

            var rowTop = -totalHeight * .5f;
            for (var i = 0; i < segments.Length; i++)
            {
                var seg = segments[i];
                FoliaText font;
                float rowSize;
                if (seg.IsTilt)
                {
                    font = _tiltFont!;
                    rowSize = size;
                }
                else if (seg.IsShortLastLine)
                {
                    font = _shortFont!;
                    rowSize = size * TiltLayout.ShortLastBoost;
                }
                else
                {
                    font = _normalFont;
                    rowSize = size;
                }

                var tracking = rowSize * (seg.IsTilt ? TiltTrackingEm : NormalTrackingEm);
                var shaped = font.Shape(seg.Text, tracking);
                var glyphs = new List<FoliaGlyph>(shaped.Count);
                foreach (var glyph in shaped)
                {
                    LyricAnimationTiming? timing = null;
                    if (timings.TryGetValue(seg.CharOffset + glyph.Start, out var found)) timing = found;
                    glyphs.Add(glyph with { Timing = timing });
                }

                var inkWidth = glyphs.Count > 0 ? glyphs[^1].X + glyphs[^1].Width : 0f;
                float originX;
                float visualWidth;
                if (seg.IsTilt)
                {
                    visualWidth = inkWidth + TiltSkew * (font.Descent - font.Ascent) + rowSize * .05f;
                    originX = -inkWidth * .5f + TiltSkew * (font.Ascent + font.Descent) * .5f;
                }
                else
                {
                    visualWidth = inkWidth + rowSize * .02f;
                    originX = -inkWidth * .5f;
                }

                var startMs = double.MaxValue;
                var endMs = double.MinValue;
                foreach (var glyph in glyphs)
                {
                    if (glyph.Timing is not { } timing) continue;
                    if (timing.StartTimeMs < startMs) startMs = timing.StartTimeMs;
                    if (timing.EndTimeMs > endMs) endMs = timing.EndTimeMs;
                }

                if (startMs == double.MaxValue || endMs < startMs)
                {
                    startMs = _line.StartMs;
                    endMs = _line.EndMs;
                }

                var rowCenter = rowTop + rowHeights[i] * .5f;
                var baseline = rowCenter - (font.Ascent + font.Descent) * .5f;
                var roll = FoliaMath.Hash(_lineSeed + i * 131, 31);
                var baseRot = seg.IsTilt ? -2.3f + (roll - .5f) * 1.8f : (roll - .5f) * 1.4f;
                var phase = FoliaMath.Hash(_lineSeed + i * 131, 37) * FoliaMath.Tau + i * .9f;
                rows.Add(new TiltRow
                {
                    Segment = seg,
                    Font = font,
                    Glyphs = glyphs,
                    Size = rowSize,
                    OriginX = originX,
                    VisualWidth = visualWidth,
                    CenterY = rowCenter,
                    Baseline = baseline,
                    BaseRot = baseRot,
                    Phase = phase,
                    StartMs = startMs,
                    EndMs = endMs
                });
                rowTop += rowHeights[i] + gap;
            }

            _rows = rows;

            // Halo anchor: the first visible glyph's centre in block-local coordinates.
            float haloLocalX = 0f;
            float haloLocalY = 0f;
            if (rows.Count > 0)
            {
                var first = rows[0];
                foreach (var glyph in first.Glyphs)
                {
                    if (glyph.IsSpace) continue;
                    haloLocalX = first.OriginX + glyph.X + glyph.Advance * .5f;
                    haloLocalY = first.CenterY + (first.IsTilt ? first.Size * TiltOffsetEm : 0f);
                    break;
                }
            }

            var blockTopY = _centerY - totalHeight * .5f;
            var blockBottomY = _centerY + totalHeight * .5f;
            _composition = new TiltComposition(
                _centerX, _centerY, _centerX - blockWidth * .5f, blockTopY, _centerX + blockWidth * .5f, blockBottomY,
                _centerX + haloLocalX, _centerY + haloLocalY, rows.Count > 0 ? rows[0].VisualWidth : 0f, size, 0f, _hasAux);

            _progressY = _hasAux
                ? MathF.Min(frame.H * .805f, blockBottomY + frame.H * .038f)
                : MathF.Min(frame.H * .925f, blockBottomY + frame.H * .052f);
            _progressWidth = Math.Clamp(MathF.Max(blockWidth * .58f, size * 2.2f), size * 1.6f, frame.W * (frame.Immersive ? .30f : .28f));

            // Bottom subtitle overlay: translation first, romanization tucked above it; readable, centred, measured to fit.
            var auxFace = new Typeface(new FontFamily(normalFamily), FontStyle.Normal, FontWeight.Normal);
            var auxBase = Math.Clamp(MathF.Min(frame.W * .0225f, frame.H * .033f), 15f, 27f);
            _auxY = frame.H * .888f;
            var maxAuxWidth = frame.W * (frame.Immersive ? .86f : .84f);
            if (_translation is not null)
            {
                _auxFont = FitAuxFont(auxFace, _translation, auxBase, AuxTrackingEm, maxAuxWidth, 12f);
                _auxSize = _auxFont.Size;
            }

            if (_romanization is not null)
            {
                var romanBase = Math.Clamp(auxBase * .80f, 12f, 21f);
                _romanFont = FitAuxFont(auxFace, _romanization, romanBase, RomanTrackingEm, maxAuxWidth, 11f);
            }

            _romanY = _translation is not null ? _auxY - MathF.Max(_auxSize * 1.55f, 21f) : _auxY;

            // Memory of the previous line: a big, soft echo that drifts up and dissolves as the new line settles.
            if (frame.Index > 0)
            {
                var previous = frame.Source.Lines[frame.Index - 1].Text.Trim();
                if (previous.Length > 0 && !string.Equals(previous, trimmed, StringComparison.Ordinal))
                {
                    var ghostSize = MathF.Max(24f, size * 1.04f);
                    var ghostFont = new FoliaText(normalFace, ghostSize, normalWeight);
                    var ghostGlyphs = ghostFont.Shape(previous, ghostSize * .03f);
                    var ghostWidth = ghostGlyphs.Count > 0 ? ghostGlyphs[^1].X + ghostGlyphs[^1].Width : 0f;
                    if (ghostWidth > 1f)
                    {
                        _ghostFont = ghostFont;
                        _ghostGlyphs = ghostGlyphs;
                        _ghostWidth = ghostWidth;
                    }
                    else
                    {
                        ghostFont.Dispose();
                    }
                }
            }

            if (rows.Count > 0)
            {
                var padX = size * .32f;
                var padY = size * .12f;
                var left = Math.Clamp(_centerX - blockWidth * .5f - padX, 0f, frame.W);
                var top = Math.Clamp(blockTopY - padY, 0f, frame.H);
                var right = Math.Clamp(_centerX + blockWidth * .5f + padX, 0f, frame.W);
                var bottom = Math.Clamp(blockBottomY + padY, 0f, frame.H);
                _hit = new Rect(left, top, MathF.Max(0f, right - left), MathF.Max(0f, bottom - top));
            }
        }

        public void RegisterTargets(List<(Rect Area, int Index)> targets)
        {
            if (_hit.Width > .5 && _hit.Height > .5) targets.Add((_hit, _index));
        }

        public override void Paint(SKCanvas canvas, in FoliaFrame frame)
        {
            var reduce = frame.ReduceMotion;
            var audio = frame.Audio;
            var time = reduce ? 0f : (float)frame.Time;
            var energy = reduce
                ? 0f
                : FoliaMath.Clamp01(audio.HasSignal
                    ? audio.Bass * .62f + audio.Level * .22f + audio.Beat * .32f
                    : audio.WordPulse * .68f);
            var beat = reduce ? 0f : (audio.HasSignal ? audio.Beat : audio.WordPulse * .50f);
            var exit = reduce ? 0f : FoliaMath.Smooth(frame.Exit);
            var fade = 1f - exit;
            var elapsed = (float)frame.ElapsedMs;

            var breath = reduce
                ? 1f
                : 1f + MathF.Sin(time * .82f + _lineSeed * .013f) * .008f + energy * .018f + beat * .009f;
            var blockRot = reduce
                ? 0f
                : _blockBaseRot + MathF.Sin(time * .36f + 1.1f) * .85f + beat * .45f + exit * 1.6f;
            var driftY = reduce
                ? 0f
                : MathF.Sin(time * .58f + .7f) * _size * .022f + energy * _size * .012f - exit * _size * .16f;
            var contentAppear = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((elapsed + 260f) / 520f));
            var comp = _composition with { Progress = FoliaMath.Clamp01(frame.Progress) };

            TiltDecor.PaintBackdrop(canvas, frame, comp, energy, beat);
            FoliaDecor.TextBackdrop(canvas, frame, _centerX, _centerY + driftY,
                MathF.Max(_blockWidth * .70f, _size * 3.0f), MathF.Max(_totalHeight * .94f, _size * 2.5f),
                frame.Light ? .40f : .36f);
            if (!reduce) PaintGhost(canvas, frame, fade);

            if (_rows.Count > 0)
            {
                var first = _rows[0];
                var steamX = _centerX + first.OriginX + first.VisualWidth * .34f;
                var steamY = _centerY - _totalHeight * .5f + driftY * .6f;
                TiltDecor.PaintSteam(canvas, frame, steamX, steamY, _size,
                    MathF.Max(_size * .62f, first.VisualWidth * .34f), energy, fade, contentAppear);

                canvas.Save();
                canvas.Translate(_centerX, _centerY + driftY);
                canvas.RotateDegrees(blockRot);
                canvas.Scale(breath, breath);
                var row0Appear = reduce
                    ? 1f
                    : FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.PositionMs - (first.StartMs - RevealLeadMs)) / 420d)));
                TiltDecor.PaintHalo(canvas, frame, _composition.Row0CenterX - _centerX,
                    _composition.Row0CenterY - _centerY, _size, energy, beat, fade, row0Appear, reduce);
                foreach (var row in _rows) PaintRow(canvas, frame, row, energy, beat, fade, reduce);
                canvas.Restore();
            }

            TiltDecor.PaintProgress(canvas, frame, _progressY, _progressWidth, fade, energy, reduce);
            TiltDecor.PaintSparkles(canvas, frame, comp, energy, beat, fade, contentAppear, reduce);
            PaintAuxiliary(canvas, frame, fade, reduce);
        }

        private void PaintRow(SKCanvas canvas, in FoliaFrame frame, TiltRow row, float energy, float beat, float fade,
            bool reduce)
        {
            var position = frame.PositionMs;
            var time = reduce ? 0f : (float)frame.Time;
            var size = row.Size;
            var isTilt = row.IsTilt;

            float rt;
            float rowIn;
            float rowAlpha;
            if (reduce)
            {
                rt = 4f;
                rowIn = 1f;
                rowAlpha = 1f;
            }
            else
            {
                rt = (float)((position - (row.StartMs - RevealLeadMs)) / 1000d);
                if (rt <= 0f) return;
                rowIn = FoliaMath.EaseOutCubic(FoliaMath.Clamp01(rt / .55f));
                rowAlpha = FoliaMath.Smooth(FoliaMath.Clamp01(rt / .30f));
            }

            rowAlpha *= fade;
            if (rowAlpha <= .004f) return;

            var rowScale = isTilt ? FoliaMath.Lerp(.92f, 1f, rowIn) : 1f;
            var rowDrop = reduce ? 0f : (1f - rowIn) * size * (isTilt ? .26f : .21f);
            var rowFloat = reduce ? 0f : MathF.Sin(time * .74f + row.Phase) * size * .018f;
            var rowRot = reduce
                ? 0f
                : row.BaseRot * rowIn + MathF.Sin(time * .52f + row.Phase * 1.6f) * .55f + (isTilt ? -beat * .9f : beat * .35f);
            var rowCenter = row.CenterY;

            canvas.Save();
            canvas.Translate(0f, rowCenter + rowDrop + rowFloat);
            canvas.RotateDegrees(rowRot);
            canvas.Scale(rowScale, rowScale);
            canvas.Translate(0f, -rowCenter);

            if (isTilt)
            {
                canvas.Save();
                canvas.Translate(0f, row.Baseline);
                canvas.Skew(-TiltSkew, 0f);
                PaintGlyphs(canvas, frame, row, 0f, rt, rowAlpha, reduce, energy, beat, time);
                canvas.Restore();
            }
            else
            {
                PaintGlyphs(canvas, frame, row, row.Baseline, rt, rowAlpha, reduce, energy, beat, time);
            }

            canvas.Restore();
        }

        private static void PaintGlyphs(SKCanvas canvas, in FoliaFrame frame, TiltRow row, float baselineY, float rt,
            float rowAlpha, bool reduce, float energy, float beat, float time)
        {
            var glyphs = row.Glyphs;
            if (glyphs.Count == 0) return;
            var size = row.Size;
            var isTilt = row.IsTilt;
            var palette = frame.Palette;
            var light = frame.Light;
            var position = frame.PositionMs;

            // Glyph states live on the stack: Paint may run concurrently for different frames, so nothing is cached here.
            Span<GlyphState> states = glyphs.Count <= 160 ? stackalloc GlyphState[glyphs.Count] : new GlyphState[glyphs.Count];
            var visIndex = 0;
            var delay = isTilt ? .05f : .04f;
            for (var i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                if (glyph.IsSpace)
                {
                    states[i] = default;
                    continue;
                }

                var ci = visIndex++;
                var charIn = 1f;
                if (!reduce)
                {
                    var ct = rt - ci * delay;
                    charIn = FoliaMath.Smooth(FoliaMath.Clamp01(ct / .40f));
                    if (charIn <= .0025f)
                    {
                        states[i] = default;
                        continue;
                    }
                }

                var (highlight, lift, glow, sampleScale) = FoliaLine.Sample(glyph, position);
                var reach = FoliaMath.Smooth(FoliaMath.Clamp01(highlight));
                var pulse = reduce ? 0f : CharPulse(position, glyph.Timing);
                float scale;
                if (reduce)
                {
                    scale = 1f + (sampleScale - 1f) * .45f;
                }
                else
                {
                    scale = (1f + pulse * (isTilt ? .16f : .14f)) * (1f + (sampleScale - 1f) * .65f);
                    scale *= 1f + (isTilt ? .016f : .010f) *
                        (MathF.Sin(time * 3.1f + ci * .9f + row.Phase) * .5f + beat * .8f);
                }

                var dy = 0f;
                if (isTilt)
                {
                    var yOffset = size * TiltOffsetEm;
                    var sign = (ci & 1) == 0 ? -1f : 1f;
                    dy = sign * yOffset;
                    if (!reduce)
                    {
                        dy += sign * (1f - charIn) * yOffset;
                        dy += MathF.Sin(time * 1.05f + ci * .62f + row.Phase) * size * (.012f + .022f * energy);
                        dy -= lift * size * .55f;
                    }
                }
                else if (!reduce)
                {
                    dy = -lift * size * .42f;
                }

                states[i] = new GlyphState
                {
                    Visible = true,
                    X = row.OriginX + glyph.X,
                    Y = dy,
                    Advance = glyph.Advance,
                    Scale = scale,
                    CharIn = charIn,
                    Reach = reach,
                    Pulse = pulse,
                    Glow = glow
                };
            }

            // Palette: normal rows wake from muted ink to warm gold-white; tilt rows wake from a light accent
            // outline / faint fill into a bright, glowing accent. Both stay strictly inside the theme palette.
            var baseNormal = light ? FoliaMath.Mix(palette.Ink, palette.Paper, .38f) : FoliaMath.Mix(palette.Ink, palette.Paper, .27f);
            var reachNormal = light ? FoliaMath.Mix(palette.Ink, palette.Gold, .58f) : FoliaMath.Mix(palette.Ink, palette.Gold, .62f);
            var baseTilt = light ? FoliaMath.Mix(palette.Accent, palette.Paper, .36f) : FoliaMath.Mix(palette.Accent, palette.Paper, .06f);
            var reachTilt = light ? FoliaMath.Mix(palette.Accent, palette.Gold, .58f) : FoliaMath.Mix(palette.Accent, palette.Gold, .62f);
            var baseColor = isTilt ? baseTilt : baseNormal;
            var reachColor = isTilt ? reachTilt : reachNormal;

            var backingColor = light ? palette.Paper : palette.Shade;
            var echoColor = light ? FoliaMath.Mix(palette.Accent, palette.Ink, .20f) : palette.Accent;

            using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var outline = isTilt
                ? new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
                    StrokeWidth = MathF.Max(.8f, size * .0125f)
                }
                : null;
            using var glowPaint = new SKPaint
            {
                IsAntialias = true,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.5f, size * .135f))
            };
            using var backing = isTilt
                ? new SKPaint
                {
                    IsAntialias = true,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.5f, size * .075f))
                }
                : null;
            using var echo = isTilt ? new SKPaint { IsAntialias = true } : null;

            // Pass 1: soft backing, offset echo and karaoke glow sit behind the crisp glyphs.
            for (var i = 0; i < glyphs.Count; i++)
            {
                ref readonly var st = ref states[i];
                if (!st.Visible) continue;
                var alpha = rowAlpha * st.CharIn;
                if (alpha <= .004f) continue;
                var glyph = glyphs[i];
                var cx = st.X + st.Advance * .5f;
                var cy = baselineY + st.Y - size * .36f;

                canvas.Save();
                TransformGlyph(canvas, cx, cy, st.Scale);
                if (isTilt && backing is not null && echo is not null)
                {
                    backing.Color = FoliaMath.WithAlpha(backingColor, (light ? .46f : .38f) * alpha);
                    canvas.DrawText(glyph.Text, st.X, baselineY + st.Y + size * .030f, glyph.Font, backing);
                    echo.Color = FoliaMath.WithAlpha(echoColor, (light ? .13f : .17f) * alpha * (.55f + .45f * st.Reach));
                    canvas.DrawText(glyph.Text, st.X + size * .030f, baselineY + st.Y + size * .026f, glyph.Font, echo);
                }

                var glowAmount = alpha * (st.Reach * .44f + st.Glow * .50f + st.Pulse * .26f + (isTilt ? .05f : 0f));
                if (glowAmount > .018f)
                {
                    glowPaint.Color = FoliaMath.WithAlpha(reachColor, glowAmount * (light ? .44f : .72f));
                    canvas.DrawText(glyph.Text, st.X, baselineY + st.Y, glyph.Font, glowPaint);
                }

                canvas.Restore();
            }

            // Pass 2: crisp fill; tilt rows also get an outline so unsung glyphs read as a light italic outline
            // that fills in as the karaoke highlight reaches them.
            for (var i = 0; i < glyphs.Count; i++)
            {
                ref readonly var st = ref states[i];
                if (!st.Visible) continue;
                var alpha = rowAlpha * st.CharIn;
                if (alpha <= .004f) continue;
                var glyph = glyphs[i];
                var cx = st.X + st.Advance * .5f;
                var cy = baselineY + st.Y - size * .36f;
                var color = FoliaMath.Mix(baseColor, reachColor, st.Reach);

                canvas.Save();
                TransformGlyph(canvas, cx, cy, st.Scale);
                fill.Color = FoliaMath.WithAlpha(color, alpha * (isTilt
                    ? FoliaMath.Lerp(light ? .50f : .50f, 1f, st.Reach)
                    : FoliaMath.Lerp(light ? .68f : .72f, 1f, st.Reach)));
                canvas.DrawText(glyph.Text, st.X, baselineY + st.Y, glyph.Font, fill);
                if (outline is not null)
                {
                    outline.Color = FoliaMath.WithAlpha(FoliaMath.Mix(color, reachColor, st.Reach * .5f),
                        alpha * FoliaMath.Lerp(.74f, 1f, st.Reach));
                    canvas.DrawText(glyph.Text, st.X, baselineY + st.Y, glyph.Font, outline);
                }

                canvas.Restore();
            }
        }

        private static void TransformGlyph(SKCanvas canvas, float cx, float cy, float scale)
        {
            if (MathF.Abs(scale - 1f) < .0015f) return;
            canvas.Translate(cx, cy);
            canvas.Scale(scale, scale);
            canvas.Translate(-cx, -cy);
        }

        private void PaintGhost(SKCanvas canvas, in FoliaFrame frame, float fade)
        {
            if (_ghostFont is null || _ghostGlyphs is null || _ghostWidth <= 1f) return;
            var palette = frame.Palette;
            var t = FoliaMath.Clamp01((float)(frame.ElapsedMs / 2200d));
            var alpha = (frame.Light ? .07f : .075f) * (1f - FoliaMath.Smooth(t)) * fade;
            if (alpha <= .004f) return;

            var scaleX = MathF.Min(1f + t * .035f, frame.W * .94f / _ghostWidth);
            var y = _centerY - _size * .04f - t * _size * .32f;
            var font = _ghostFont;
            var baseline = -(font.Ascent + font.Descent) * .5f;
            var half = _ghostWidth * .5f;
            var tint = FoliaMath.Mix(palette.Ink, palette.Paper, frame.Light ? .10f : .25f);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.6f, _size * .060f)),
                Shader = SKShader.CreateLinearGradient(new SKPoint(-half, 0f), new SKPoint(half, 0f),
                    [
                        FoliaMath.WithAlpha(tint, alpha * .08f),
                        FoliaMath.WithAlpha(tint, alpha),
                        FoliaMath.WithAlpha(tint, alpha),
                        FoliaMath.WithAlpha(tint, alpha * .08f)
                    ], [0f, .24f, .76f, 1f], SKShaderTileMode.Clamp)
            };

            canvas.Save();
            canvas.Translate(_centerX, y);
            canvas.RotateDegrees(_blockBaseRot * .6f + t * 1.2f);
            canvas.Scale(scaleX, 1f);
            foreach (var glyph in _ghostGlyphs)
            {
                if (glyph.IsSpace) continue;
                canvas.DrawText(glyph.Text, -half + glyph.X, baseline, glyph.Font, paint);
            }

            canvas.Restore();
        }

        private void PaintAuxiliary(SKCanvas canvas, in FoliaFrame frame, float fade, bool reduce)
        {
            if (!_hasAux) return;
            var appear = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.ElapsedMs - 160d) / 520d)));
            var alpha = appear * fade;
            if (alpha <= .01f) return;
            var palette = frame.Palette;
            var light = frame.Light;
            var slide = reduce ? 0f : (1f - appear) * 7f;

            if (_translation is not null && _auxFont is not null)
            {
                var s = _auxFont.Size;
                var w = _auxFont.Measure(_translation, s * AuxTrackingEm);
                var y = _auxY + slide;
                FoliaDecor.TextBackdrop(canvas, frame, frame.W * .5f, y, w * .62f + s * 4.5f, s * 2.7f, light ? .62f : .60f);
                var x = (frame.W - w) * .5f;
                using var shadow = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(light ? palette.Paper : palette.Shade, (light ? .80f : .70f) * alpha),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.7f, s * .20f))
                };
                _auxFont.Draw(canvas, _translation, x, _auxFont.BaselineAt(y) + s * .025f, shadow, s * AuxTrackingEm);
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(
                        light ? FoliaMath.Mix(palette.Ink, palette.Paper, .12f) : FoliaMath.Mix(palette.InkSoft, palette.Ink, .30f),
                        (light ? .88f : .95f) * alpha)
                };
                _auxFont.Draw(canvas, _translation, x, _auxFont.BaselineAt(y), paint, s * AuxTrackingEm);
            }

            if (_romanization is not null && _romanFont is not null)
            {
                var s = _romanFont.Size;
                var w = _romanFont.Measure(_romanization, s * RomanTrackingEm);
                var y = _romanY + slide;
                FoliaDecor.TextBackdrop(canvas, frame, frame.W * .5f, y, w * .62f + s * 4.5f, s * 2.7f, light ? .58f : .56f);
                var x = (frame.W - w) * .5f;
                using var shadow = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(light ? palette.Paper : palette.Shade, (light ? .78f : .64f) * alpha),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.6f, s * .22f))
                };
                _romanFont.Draw(canvas, _romanization, x, _romanFont.BaselineAt(y) + s * .03f, shadow, s * RomanTrackingEm);
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(
                        light ? FoliaMath.Mix(palette.Accent, palette.Ink, .35f) : FoliaMath.Mix(palette.Accent, palette.Ink, .38f),
                        (light ? .88f : .88f) * alpha)
                };
                _romanFont.Draw(canvas, _romanization, x, _romanFont.BaselineAt(y), paint, s * RomanTrackingEm);
            }
        }

        private static FoliaText FitAuxFont(Typeface face, string text, float preferredSize, float trackingEm, float maxWidth,
            float minSize)
        {
            var font = new FoliaText(face, preferredSize, FontWeight.Normal);
            var width = font.Measure(text, font.Size * trackingEm);
            if (width <= maxWidth) return font;
            var fitted = MathF.Max(minSize, font.Size * maxWidth / width * .98f);
            font.Dispose();
            return new FoliaText(face, fitted, FontWeight.Normal);
        }

        private static float RowHeightAtBase(TiltSegment segment, float baseSize) =>
            baseSize * (segment.IsShortLastLine ? TiltLayout.ShortLastBoost : 1f) * (segment.IsTilt ? TiltRowEm : NormalRowEm);

        private static float RowWidthAtBase(TiltSegment segment, FoliaText normal, FoliaText shortFont, FoliaText tilt)
        {
            if (segment.IsTilt) return MeasureVisual(tilt, segment.Text, TiltTrackingEm, true);
            if (segment.IsShortLastLine) return MeasureVisual(shortFont, segment.Text, NormalTrackingEm, false);
            return MeasureVisual(normal, segment.Text, NormalTrackingEm, false);
        }

        private static float MeasureRows(TiltSegment[] segments, FoliaText normal, FoliaText shortFont, FoliaText tilt,
            float[] widths)
        {
            var widest = 0f;
            for (var i = 0; i < segments.Length; i++)
            {
                widths[i] = RowWidthAtBase(segments[i], normal, shortFont, tilt);
                if (widths[i] > widest) widest = widths[i];
            }

            return widest;
        }

        private static float MeasureVisual(FoliaText font, string text, float trackingEm, bool tilt)
        {
            if (text.Length == 0) return 0f;
            var ink = font.Measure(text, font.Size * trackingEm);
            if (!tilt) return ink + font.Size * .02f;
            return ink + TiltSkew * (font.Descent - font.Ascent) + font.Size * .05f;
        }

        /// <summary>
        /// folia's per-character pulse: a sine swell over the glyph's sung window (clamped to 0.2–0.9 s), followed by
        /// a short afterglow that decays to rest. Drives the pop scale (and a little of the tilt lift / glow).
        /// </summary>
        private static float CharPulse(double positionMs, LyricAnimationTiming? timing)
        {
            if (timing is not { } t) return 0f;
            var duration = Math.Clamp(t.EndTimeMs - t.StartTimeMs, 200d, 900d);
            var elapsed = positionMs - t.StartTimeMs;
            if (elapsed <= 0d) return 0f;
            if (elapsed <= duration) return MathF.Sin((float)(elapsed / duration * Math.PI));
            var after = elapsed - duration;
            var ramp = duration * 1.35d;
            if (after >= ramp) return 0f;
            var fall = (float)(1d - after / ramp);
            return .22f * fall * fall;
        }

        /// <summary>
        /// The tilt row wants a lighter, calligraphic face. Noto Serif SC (with kana + Latin) is tried first; if no
        /// serif with full coverage is installed, the theme family is used at normal weight and only skewed.
        /// </summary>
        private static (string Family, FontWeight Weight) ResolveTiltFace(in FoliaFrame frame, string sample)
        {
            var fallbackFamily = frame.Typeface.FontFamily.Name;
            if (string.IsNullOrWhiteSpace(fallbackFamily)) fallbackFamily = "Microsoft YaHei";
            foreach (var family in SerifFamilies)
            {
                SKTypeface? typeface;
                try
                {
                    typeface = SKFontManager.Default.MatchFamily(family,
                        new SKFontStyle(SKFontStyleWeight.Light, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));
                }
                catch
                {
                    typeface = null;
                }

                if (typeface is null) continue;
                var covered = true;
                using (var probe = new SKFont(typeface, 24f))
                {
                    foreach (var rune in sample.EnumerateRunes())
                    {
                        if (rune.Value <= 0x7f || Rune.IsWhiteSpace(rune)) continue;
                        if (probe.GetGlyph(rune.Value) == 0)
                        {
                            covered = false;
                            break;
                        }
                    }
                }

                typeface.Dispose();
                if (covered) return (family, FontWeight.Light);
            }

            return (fallbackFamily, FontWeight.Normal);
        }

        public override void Dispose()
        {
            _normalFont.Dispose();
            _shortFont?.Dispose();
            _tiltFont?.Dispose();
            _auxFont?.Dispose();
            _romanFont?.Dispose();
            _ghostFont?.Dispose();
        }
    }
}
