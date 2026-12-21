using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 流光 / Luminous. A loose, breathing single-line typesetting: words wake one by one around the centre, each with
/// folia's lift / glow envelope, a soft gold bloom and a gentle float. The theme accent lights the sung words.
/// </summary>
internal class ClassicScene : IFoliaScene
{
    private ClassicArt? _art;
    private LayoutKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = new LayoutKey(frame.Index, frame.Text, frame.Typeface.FontFamily.Name,
            (int)frame.Typeface.Weight, frame.Typeface.Style, (int)MathF.Round(frame.W),
            (int)MathF.Round(frame.H), frame.Immersive, frame.Translation, frame.Romanization);
        if (_art is null || key != _key)
        {
            _art = new ClassicArt(frame);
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

    private readonly record struct LayoutKey(int Index, string Text, string Font, int Weight, FontStyle Style,
        int Width, int Height, bool Immersive, string? Translation, string? Romanization);

    private sealed class ClassicArt : FoliaArt
    {
        private readonly List<Unit> _units = [];
        private readonly FoliaText _font;
        private readonly FoliaLine _line;
        private readonly float _size;
        private readonly float _centerY;
        private readonly float _blockTop;
        private readonly float _blockBottom;
        private readonly float _totalWidth;
        private readonly float _maxWidth;
        private readonly bool _immersive;
        private readonly bool _hasAux;
        private readonly int _seed;
        private readonly int _index;
        private readonly Rect _hit;
        private FoliaText? _auxFont;
        private FoliaText? _romanFont;
        private float _auxSize;

        private sealed class Unit
        {
            public required int FirstGlyph;
            public required int GlyphCount;
            public required int LastGlyph;
            public required float Width;
            public required float BaseX;
            public required float BaseDy;
            public required float BaseRot;
            public required float BaseScale;
            public required float Phase;
            public required float JitterX;
            public required double StartMs;
            public required double EndMs;
            public float BaselineY;
            public float CenterY;
        }

        public ClassicArt(in FoliaFrame frame)
        {
            _immersive = frame.Immersive;
            _index = frame.Index;
            _seed = unchecked((int)((uint)frame.Seed ^ ((uint)frame.Index * 2654435761u)));
            _maxWidth = frame.W * (_immersive ? .84f : .86f);
            var weight = (int)frame.Typeface.Weight >= (int)FontWeight.SemiBold ? frame.Typeface.Weight : FontWeight.SemiBold;
            var typeface = new Typeface(frame.Typeface.FontFamily, frame.Typeface.Style, weight);
            var size = Math.Clamp(MathF.Min(frame.H * (_immersive ? .215f : .175f), frame.W * .125f), 24, 168);
            FoliaText font;
            FoliaLine line;
            List<Unit> units;
            var rows = 1;
            float total;
            for (var attempt = 0; ; attempt++)
            {
                font = new FoliaText(typeface, size, weight);
                line = FoliaLine.Create(frame.Source, font, letterSpacing: size * .012f);
                units = BuildUnits(frame, line, size);
                var single = RowWidth(units, 0, units.Count, size);
                // Long lines read much better as a balanced two/three-row block than as a tiny single row.
                rows = single > _maxWidth * 1.18f && units.Count >= 4
                    ? single > _maxWidth * 2.35f && units.Count >= 8 ? 3 : 2
                    : 1;
                if (rows == 1)
                {
                    total = single;
                }
                else
                {
                    // Long lines prioritise legibility: near-uniform word sizes, almost no rotation and clean gaps.
                    foreach (var unit in units)
                    {
                        unit.BaseRot *= .22f;
                        unit.BaseScale = 1f + (unit.BaseScale - 1f) * .12f;
                        unit.JitterX = 0f;
                    }
                    var rowCuts = SplitRows(units, rows, size);
                    total = 0;
                    for (var r = 0; r + 1 < rowCuts.Count; r++) total = MathF.Max(total, RowWidth(units, rowCuts[r], rowCuts[r + 1], size));
                }

                if (total <= _maxWidth || attempt >= 4 || size <= 26)
                {
                    break;
                }

                size = MathF.Max(24, size * _maxWidth / total * .965f);
                font.Dispose();
            }

            _font = font;
            _line = line;
            _size = size;
            _units.Clear();
            _units.AddRange(units);
            _hasAux = !string.IsNullOrWhiteSpace(frame.Translation) || !string.IsNullOrWhiteSpace(frame.Romanization);
            _centerY = frame.H * (_immersive ? .475f : .455f) - (_hasAux ? frame.H * .025f : 0);
            var gap = size * .24f;
            var rowPitch = size * 1.03f + size * .18f;
            var blockHeight = rows * size * 1.03f + (rows - 1) * size * .18f;
            _blockTop = _centerY - blockHeight * .5f;
            _blockBottom = _blockTop + blockHeight;
            List<int> cuts = rows == 1 ? [0, _units.Count] : SplitRows(_units, rows, size);
            _totalWidth = 0;
            for (var r = 0; r < rows; r++)
            {
                var from = cuts[r];
                var to = cuts[r + 1];
                var rowWidth = RowWidth(_units, from, to, size);
                _totalWidth = MathF.Max(_totalWidth, rowWidth);
                var rowCenterY = _blockTop + r * rowPitch + size * .515f;
                var baseline = font.BaselineAt(rowCenterY);
                var x = (frame.W - rowWidth) * .5f;
                for (var i = from; i < to; i++)
                {
                    var unit = _units[i];
                    unit.BaseX = x + unit.JitterX;
                    unit.BaselineY = baseline;
                    unit.CenterY = rowCenterY;
                    x += unit.Width + gap;
                }
            }

            var left = (frame.W - _totalWidth) * .5f;
            var top = _blockTop - size * .12f;
            _hit = new Rect(Math.Clamp(left - size * .2f, 0, frame.W), Math.Clamp(top, 0, frame.H),
                Math.Min(_totalWidth + size * .4f, frame.W), Math.Min(blockHeight + size * .24f, frame.H));
        }

        private static float RowWidth(List<Unit> units, int from, int to, float size)
        {
            var total = 0f;
            for (var i = from; i < to && i < units.Count; i++) total += units[i].Width;
            return total + size * .24f * Math.Max(0, Math.Min(to, units.Count) - from - 1);
        }

        private static List<int> SplitRows(List<Unit> units, int rows, float size)
        {
            // Choose cut points that minimise the widest row (small search; unit counts are tiny).
            rows = Math.Clamp(rows, 1, Math.Max(1, units.Count));
            var best = new List<int>(rows + 1);
            for (var r = 0; r <= rows; r++) best.Add(units.Count * r / rows);
            var bestWidth = 0f;
            for (var r = 0; r < rows; r++) bestWidth = MathF.Max(bestWidth, RowWidth(units, best[r], best[r + 1], size));
            if (rows != 2 && rows != 3) return best;
            if (rows == 2)
            {
                for (var cut = 1; cut < units.Count; cut++)
                {
                    var width = MathF.Max(RowWidth(units, 0, cut, size), RowWidth(units, cut, units.Count, size));
                    if (width >= bestWidth) continue;
                    bestWidth = width;
                    best = [0, cut, units.Count];
                }

                return best;
            }

            for (var first = 1; first < units.Count - 1; first++)
            for (var second = first + 1; second < units.Count; second++)
            {
                var width = MathF.Max(RowWidth(units, 0, first, size),
                    MathF.Max(RowWidth(units, first, second, size), RowWidth(units, second, units.Count, size)));
                if (width >= bestWidth) continue;
                bestWidth = width;
                best = [0, first, second, units.Count];
            }

            return best;
        }

        private List<Unit> BuildUnits(in FoliaFrame frame, FoliaLine line, float size)
        {
            var glyphs = line.Glyphs;
            var result = new List<Unit>();
            var visibleWords = line.Words.Where(w => w.Width > 0 && !string.IsNullOrWhiteSpace(w.Text)).ToList();
            if (visibleWords.Count >= 2)
            {
                foreach (var word in visibleWords)
                {
                    var first = word.FirstGlyph;
                    var last = Math.Min(glyphs.Count, word.FirstGlyph + word.GlyphCount);
                    while (last > first + 1 && glyphs[last - 1].IsSpace) last--;
                    if (last <= first) continue;
                    result.Add(CreateUnit(frame, line, size, first, last, word.StartMs, word.EndMs, result.Count));
                }

                if (result.Count >= 2) return result;
                result.Clear();
            }

            if (visibleWords.Count == 1 && visibleWords[0].Text.Any(char.IsLetter) &&
                visibleWords[0].Text.Any(c => !FoliaLine.IsCjkChar(c)) && visibleWords[0].Width > 0)
            {
                var word = visibleWords[0];
                var first = word.FirstGlyph;
                var last = Math.Min(glyphs.Count, word.FirstGlyph + word.GlyphCount);
                while (last > first + 1 && glyphs[last - 1].IsSpace) last--;
                if (last > first)
                {
                    result.Add(CreateUnit(frame, line, size, first, last, word.StartMs, word.EndMs, 0));
                    return result;
                }
            }

            // Character-level providers (or plain line lyrics) fall back to grapheme chunks.
            var visible = new List<int>();
            for (var i = 0; i < glyphs.Count; i++)
                if (!glyphs[i].IsSpace) visible.Add(i);
            if (visible.Count == 0)
            {
                // Whitespace-only or empty lines still get one neutral unit.
                result.Add(new Unit
                {
                    FirstGlyph = 0, GlyphCount = 0, LastGlyph = 0, Width = 0, BaseX = 0,
                    BaseDy = 0, BaseRot = 0, BaseScale = 1, Phase = 0, JitterX = 0,
                    StartMs = line.StartMs, EndMs = line.EndMs
                });
                return result;
            }

            var single = visible.Count == 1 || (visible.Count > 4 && visible.Count <= 7);
            var index = 0;
            while (index < visible.Count)
            {
                var remaining = visible.Count - index;
                var take = single ? 1 : Math.Min(remaining, visible.Count <= 4 ? 1 : 2 + (int)(FoliaMath.Hash(_seed + index * 17, 7) * 2));
                if (remaining - take == 1 && take > 1) take++;
                var first = visible[index];
                var last = visible[index + take - 1] + 1;
                var start = glyphs[first].Timing?.StartTimeMs ??
                            line.StartMs + (glyphs[first].X / MathF.Max(1, line.Width)) * line.DurationMs;
                var end = glyphs[last - 1].Timing?.EndTimeMs ??
                          line.StartMs + ((glyphs[last - 1].X + glyphs[last - 1].Advance) / MathF.Max(1, line.Width)) * line.DurationMs;
                result.Add(CreateUnit(frame, line, size, first, last, start, end, result.Count));
                index += take;
            }

            return result;
        }

        private Unit CreateUnit(in FoliaFrame frame, FoliaLine line, float size, int first, int last,
            double start, double end, int order)
        {
            var glyphs = line.Glyphs;
            var width = glyphs[last - 1].X + glyphs[last - 1].Advance - glyphs[first].X;
            var hash = FoliaMath.Hash(_seed + order * 131, 3);
            var hash2 = FoliaMath.Hash(_seed + order * 131, 5);
            var hash3 = FoliaMath.Hash(_seed + order * 131, 9);
            var rotation = (hash - .5f) * 11f;
            // Keep the horizontal jitter well below the inter-unit gap so long lines never collide.
            var jitter = (hash2 - .5f) * size * .040f;
            if (order == 0) jitter = MathF.Min(0, jitter);
            return new Unit
            {
                FirstGlyph = first,
                LastGlyph = last,
                GlyphCount = last - first,
                Width = width,
                BaseX = 0,
                BaseDy = (hash3 - .5f) * size * .28f,
                BaseRot = rotation,
                BaseScale = .95f + hash2 * .14f,
                Phase = hash3 * FoliaMath.Tau + order * .7f,
                JitterX = jitter,
                StartMs = start,
                EndMs = end
            };
        }

        public void RegisterTargets(List<(Rect Area, int Index)> targets)
        {
            targets.Add((_hit, _index));
        }

        public override void Paint(SKCanvas canvas, in FoliaFrame frame)
        {
            var w = frame.W;
            var h = frame.H;
            var palette = frame.Palette;
            var reduce = frame.ReduceMotion;
            var time = (float)frame.Time;
            var position = frame.PositionMs;
            var audio = frame.Audio;
            var bass = audio.HasSignal ? audio.Bass : 0;
            var energy = FoliaMath.Clamp01(audio.WordPulse * .55f + bass * .55f + audio.Beat * .25f);

            FoliaDecor.Paint(canvas, frame, 1f, variant: 1, veil: .40f);
            FoliaDecor.TextBackdrop(canvas, frame, w * .5f, _centerY, w * .46f, _size * 1.65f, frame.Light ? .32f : .40f);
            FoliaDraw.Radial(canvas, w * .5f, _centerY, _size * 3.2f, palette.Gold, .045f + energy * .075f, .52f);

            // Soft halos first so the crisp glyphs sit on top of their own light.
            foreach (var unit in _units)
            {
                if (unit.GlyphCount == 0) continue;
                var cx = unit.BaseX + unit.Width * .5f;
                var active = unit.StartMs <= position ? FoliaMath.Clamp01((float)((position - unit.StartMs) / 520d)) : 0;
                var after = FoliaMath.Pulse((float)((position - unit.EndMs) / 1000d), 2.6f);
                var halo = active * .55f + after * .6f + energy * .35f;
                if (halo <= .01f) continue;
                FoliaDraw.Radial(canvas, cx, unit.CenterY - _size * .06f, _size * (1.05f + active * .25f), palette.Gold,
                    halo * .10f * (reduce ? .4f : 1f), .56f);
            }

            foreach (var unit in _units)
            {
                if (unit.GlyphCount == 0) continue;
                var cx = unit.BaseX + unit.Width * .5f;
                var signed = FuzzySigned(_seed + unit.FirstGlyph * 19);
                var start = unit.StartMs;
                var arrive = FoliaMath.EaseOutCubic(FoliaMath.Clamp01((float)((position - (start - 240)) / 430d)));
                var floatY = reduce ? 0 : MathF.Sin(time * .68f + unit.Phase) * _size * (.032f + bass * .014f);
                var enterY = reduce ? 0 : (1 - arrive) * _size * .24f * .65f;
                var rot = reduce ? 0 : unit.BaseRot * arrive + MathF.Sin(time * .47f + unit.Phase * 1.7f) * 1.25f +
                    (1 - arrive) * signed * 4.5f;
                var scale = unit.BaseScale * (.90f + .10f * arrive) * (1 + energy * .012f);
                var alpha = reduce ? 1f : FoliaMath.Lerp(.22f, 1f, arrive);
                var baseline = unit.BaselineY + unit.BaseDy + floatY + enterY;
                var origin = _line.Glyphs[unit.FirstGlyph];

                canvas.Save();
                canvas.Translate(cx, unit.CenterY + unit.BaseDy + floatY);
                canvas.RotateDegrees(rot);
                canvas.Scale(scale, scale);
                canvas.Translate(-cx, -(unit.CenterY + unit.BaseDy + floatY));
                for (var g = unit.FirstGlyph; g < unit.LastGlyph; g++)
                {
                    var glyph = _line.Glyphs[g];
                    if (glyph.IsSpace) continue;
                    var x = unit.BaseX + (glyph.X - origin.X);
                    FoliaGlow.DrawGlyph(canvas, glyph, x, baseline, position, palette, alpha, glowScale: 1.35f,
                        liftScale: 1.05f, reachOverride: palette.Gold, baseOverride: palette.Ink);
                }

                canvas.Restore();
            }

            PaintProgress(canvas, frame, palette, energy);
            PaintAuxiliary(canvas, frame, palette);
        }

        private void PaintProgress(SKCanvas canvas, in FoliaFrame frame, FoliaPalette palette, float energy)
        {
            if (frame.ReduceMotion) return;
            var y = _blockBottom + _size * .34f;
            var width = MathF.Min(_totalWidth * .78f, frame.W * .68f);
            var x = (frame.W - width) * .5f;
            var reveal = FoliaMath.EaseOutCubic(FoliaMath.Clamp01((float)(frame.ElapsedMs / 620d)));
            var fade = 1 - frame.Exit * .85f;
            var alpha = reveal * fade;
            if (alpha <= .01f) return;
            var lineWidth = MathF.Max(1, _size * .014f);
            FoliaDraw.Line(canvas, x, y, x + width, y, palette.Ink, lineWidth, .13f * alpha);
            var filled = MathF.Max(0, width * FoliaMath.Clamp01(frame.Progress));
            if (filled > 1)
            {
                FoliaDraw.GlowLine(canvas, x, y, x + filled, y, palette.Gold, lineWidth * 1.15f, (.72f + energy * .2f) * alpha);
                FoliaDraw.Line(canvas, x, y, x + filled, y, palette.Gold, lineWidth, (.95f) * alpha);
                FoliaDraw.SoftDot(canvas, x + filled, y, lineWidth * 1.65f, palette.Gold, (.9f + energy * .1f) * alpha);
            }

            FoliaDraw.SoftDot(canvas, x, y, lineWidth * 1.05f, palette.InkSoft, .55f * alpha);
            FoliaDraw.SoftDot(canvas, x + width, y, lineWidth * 1.05f, palette.InkSoft, .35f * alpha);
        }

        private void PaintAuxiliary(SKCanvas canvas, in FoliaFrame frame, FoliaPalette palette)
        {
            var translation = frame.Translation;
            var romanization = frame.Romanization;
            if (string.IsNullOrWhiteSpace(translation) && string.IsNullOrWhiteSpace(romanization)) return;
            var fade = frame.ReduceMotion ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.ElapsedMs - 160) / 520d)));
            fade *= 1 - frame.Exit * .6f;
            if (fade <= .01f) return;
            var auxSize = _auxSize;
            if (auxSize <= 0)
            {
                _auxSize = Math.Clamp(MathF.Min(frame.W * .024f, frame.H * .036f), 14, 28);
                auxSize = _auxSize;
            }

            var maxWidth = frame.W * .78f;
            var y = MathF.Min(frame.H * .88f, _blockBottom + _size * .82f);
            if (!string.IsNullOrWhiteSpace(translation))
            {
                _auxFont ??= new FoliaText(frame.Typeface, auxSize, FontWeight.Medium);
                var text = translation;
                var width = _auxFont.Measure(text, auxSize * .02f);
                if (width > maxWidth)
                {
                    _auxFont.Dispose();
                    _auxFont = new FoliaText(frame.Typeface, auxSize * maxWidth / width * .97f, FontWeight.Medium);
                }

                var textWidth = _auxFont.Measure(text, _auxFont.Size * .02f);
                var baseline = _auxFont.BaselineAt(y);
                using var shadow = new SKPaint
                {
                    IsAntialias = true, Color = FoliaMath.WithAlpha(palette.Shade, .55f * fade),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, auxSize * .20f)
                };
                _auxFont.Draw(canvas, text, (frame.W - textWidth) * .5f, baseline, shadow, _auxFont.Size * .02f);
                using var paint = new SKPaint
                {
                    IsAntialias = true, Color = FoliaMath.Mix(palette.InkSoft, palette.Ink, .72f).WithAlpha(
                        (byte)Math.Clamp((int)(235 * fade), 0, 255))
                };
                _auxFont.Draw(canvas, text, (frame.W - textWidth) * .5f, baseline, paint, _auxFont.Size * .02f);
                y -= auxSize * 1.55f;
            }

            if (!string.IsNullOrWhiteSpace(romanization))
            {
                _romanFont ??= new FoliaText(frame.Typeface, auxSize * .74f, FontWeight.Medium);
                var text = romanization;
                var width = _romanFont.Measure(text, _romanFont.Size * .035f);
                if (width > maxWidth)
                {
                    _romanFont.Dispose();
                    _romanFont = new FoliaText(frame.Typeface, _romanFont.Size * maxWidth / width * .97f, FontWeight.Medium);
                }

                var textWidth = _romanFont.Measure(text, _romanFont.Size * .035f);
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(palette.Accent, .74f * fade)
                };
                _romanFont.Draw(canvas, text, (frame.W - textWidth) * .5f, _romanFont.BaselineAt(y), paint,
                    _romanFont.Size * .035f);
            }
        }

        private static float FuzzySigned(int seed) => FoliaMath.Hash(seed, 31) * 2 - 1;

        public override void Dispose()
        {
            _font.Dispose();
            _auxFont?.Dispose();
            _romanFont?.Dispose();
        }
    }
}
