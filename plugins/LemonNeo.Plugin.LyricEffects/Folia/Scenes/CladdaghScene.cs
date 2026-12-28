using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes.Claddagh;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 回环 / Claddagh. Lyric lines ride an oblique astrolabe orbit around a glass hub: the current word is held at the
/// near point of a tilted ellipse while the rest of the line curves away along the ring, each grapheme rotating with
/// the tangent and lighting up with the shared karaoke bloom. The next line waits as a dim ghost on the far side;
/// at each line change the wheel turns 180 degrees, the incoming line swinging in over the top with a spring.
/// A loop monogram, dial, circular spectrum crown, tick bezel, comet sweeps and orbital glints make up the clockwork.
/// </summary>
internal sealed class CladdaghScene : IFoliaScene
{
    private CladdaghArt? _art;
    private LayoutKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var lines = frame.Source.Lines;
        var prev = frame.Index > 0 && frame.Index - 1 < lines.Count ? lines[frame.Index - 1].Text : null;
        var next = frame.Index + 1 < lines.Count ? lines[frame.Index + 1].Text : null;
        var key = new LayoutKey(frame.Index, frame.Text, prev, next, frame.Typeface.FontFamily.Name,
            (int)frame.Typeface.Weight, frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H),
            frame.Immersive, frame.Translation, frame.Romanization, frame.Seed);
        if (_art is null || key != _key)
        {
            _art = new CladdaghArt(frame);
            _key = key;
        }

        _art.RegisterTargets(in frame, targets);
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
    }

    private readonly record struct LayoutKey(int Index, string Text, string? PrevText, string? NextText, string Font,
        int Weight, FontStyle Style, int Width, int Height, bool Immersive, string? Translation, string? Romanization,
        int Seed);

    private sealed class CladdaghArt : FoliaArt
    {
        private readonly int _index;
        private readonly float _unit;
        private readonly float _radius;
        private readonly CladdaghLineLayout? _prev;
        private readonly CladdaghLineLayout _active;
        private readonly CladdaghLineLayout? _next;
        private readonly float _nextStartMs;
        private readonly float _activeBoost;
        private readonly float _ghostBoost;
        private readonly AuxBlock? _translation;
        private readonly AuxBlock? _romanization;
        private readonly bool _hasText;

        public CladdaghArt(in FoliaFrame frame)
        {
            _index = frame.Index;
            _unit = Math.Clamp(MathF.Min(frame.W / 1280f, frame.H / 720f), .54f, 1.7f);
            _radius = 350f * _unit;
            var weight = (int)frame.Typeface.Weight >= (int)FontWeight.Bold ? frame.Typeface.Weight : FontWeight.Bold;
            var typeface = new Typeface(frame.Typeface.FontFamily, frame.Typeface.Style, weight);
            var lines = frame.Source.Lines;

            if (frame.Index > 0 && frame.Index - 1 < lines.Count)
            {
                var prevSource = frame.Source with
                {
                    Index = frame.Index - 1, LineStartTimeMs = null, LineEndTimeMs = null, LineProgress = null,
                    Romanization = null, Translation = null
                };
                _prev = CladdaghLineLayout.Create(prevSource, typeface, weight, _radius, _unit);
            }

            _active = CladdaghLineLayout.Create(frame.Source, typeface, weight, _radius, _unit);
            _hasText = _active.Line.Glyphs.Count > 0;

            if (frame.Index + 1 < lines.Count)
            {
                var nextSource = frame.Source with
                {
                    Index = frame.Index + 1, LineStartTimeMs = null, LineEndTimeMs = null, LineProgress = null,
                    Romanization = null, Translation = null
                };
                _next = CladdaghLineLayout.Create(nextSource, typeface, weight, _radius, _unit);
                _nextStartMs = lines[frame.Index + 1].EffectiveStartTimeMs ??
                               (float)(frame.ElapsedMs + frame.DurationMs);
            }

            _activeBoost = _active.Long ? .25f : CladdaghRingText.FocusPowerBoost;
            _ghostBoost = .24f;

            var auxSize = Math.Clamp(MathF.Min(frame.H * .0275f, frame.W * .0195f), 13f, 27f);
            var maxWidth = frame.W * .68f;
            if (!string.IsNullOrWhiteSpace(frame.Translation))
            {
                _translation = AuxBlock.Create(typeface, FontWeight.Medium, frame.Translation!.Trim(), auxSize, maxWidth,
                    .028f, 13f, 2);
            }

            if (!string.IsNullOrWhiteSpace(frame.Romanization))
            {
                _romanization = AuxBlock.Create(typeface, FontWeight.Medium, frame.Romanization!.Trim(), auxSize * .78f,
                    maxWidth, .04f, 11f, 2);
            }
        }

        public void RegisterTargets(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
        {
            var stage = new CladdaghStage(in frame);
            var phase = CladdaghRingText.PhaseFor(in frame);
            var rotActive = (1f - phase) * MathF.PI;
            var focus = _active.FocusX(frame.PositionMs);
            var paint = new CladdaghLinePaint(rotActive, focus, MathF.Abs(phase - 1f),
                phase > 1f ? FoliaMath.Clamp01(2f - phase) : 1f, 1f, true, false, frame.Index == 0,
                (float)frame.ElapsedMs);
            var bounds = _hasText
                ? CladdaghRingText.HitBounds(in frame, in stage, _active, in paint, _activeBoost)
                : SKRect.Empty;
            if (bounds.Width <= 1f || bounds.Height <= 1f)
            {
                var o = stage.Orbit;
                bounds = new SKRect(o.Cx - o.Rx * .62f, o.Cy - o.Ry * .70f, o.Cx + o.Rx * .62f, o.Cy + o.Ry * .70f);
            }

            var left = Math.Clamp(bounds.Left - 6f, 0f, frame.W);
            var top = Math.Clamp(bounds.Top - 6f, 0f, frame.H);
            var right = Math.Clamp(bounds.Right + 6f, 0f, frame.W);
            var bottom = Math.Clamp(bounds.Bottom + 6f, 0f, frame.H);
            if (right - left > 2f && bottom - top > 2f)
            {
                targets.Add((new Rect(left, top, right - left, bottom - top), _index));
            }
        }

        public override void Paint(SKCanvas canvas, in FoliaFrame frame)
        {
            var s = new CladdaghStage(in frame);
            var k = s.Kit;
            var o = s.Orbit;
            var pos = frame.PositionMs;
            var elapsed = (float)frame.ElapsedMs;

            // ---- atmosphere & calm pool behind the clockwork
            FoliaDecor.Paint(canvas, frame, .88f, variant: 5, veil: .46f, dust: true, shapes: true);
            FoliaDraw.Radial(canvas, s.Cx, s.Cy, o.Rx * 1.80f, s.Light ? k.Warm : k.Accent, .065f + s.Energy * .050f, .82f);
            FoliaDecor.TextBackdrop(canvas, frame, s.Cx, s.Cy, o.Rx * 1.46f, o.Rx * 1.08f, s.Light ? .32f : .42f);
            CladdaghOrrery.PaintStars(canvas, in s);

            // ---- wheel angle
            var phase = CladdaghRingText.PhaseFor(in frame);
            var rotActive = (1f - phase) * MathF.PI;
            var rotPrev = -phase * MathF.PI;
            var rotNext = (2f - phase) * MathF.PI;
            var focusActive = _active.FocusX(pos);
            var exitEase = FoliaMath.EaseInOutCubic(frame.Exit);

            // ---- sung rail along the inner guide ring
            var rail = default(CladdaghRail);
            if (_hasText && MathF.Cos(rotActive) > .04f)
            {
                var firstDelta = (_active.CenterX[_active.FirstGlyph] - focusActive) * _active.ArcScale / o.Rx;
                var to = rotActive;
                var from = to + MathF.Min(0f, firstDelta);
                var span = MathF.Min(1.55f, to - from);
                from = to - span;
                if (span > .03f && MathF.Cos(to - span * .5f) > .12f)
                    rail = new CladdaghRail(true, from, to);
            }

            CladdaghOrrery.PaintOrbit(canvas, in s, in rail);
            CladdaghOrrery.PaintBeam(canvas, in s);
            CladdaghOrrery.PaintHub(canvas, in s);
            CladdaghOrrery.PaintOrbitParticles(canvas, in s);

            // ---- ghost of the next line on the far arc
            if (_next is not null && !_next.Long && (!_active.Long || phase > 1.001f))
            {
                var lead = FoliaMath.Clamp01((float)((pos - (_nextStartMs - 340f)) / 340f));
                var entry = s.Reduce ? .95f : .70f + .30f * lead;
                var focusNextOwn = _next.FocusX(pos);
                var driftPx = 0f;
                if (!s.Reduce)
                {
                    var activeFocusAngle = (focusActive - _active.Width * .5f) * _active.ArcScale / o.Rx;
                    var progress = FoliaMath.Clamp01(frame.Progress);
                    var backFollow = .30f * MathF.PI * (1f - MathF.Pow(1f - progress, 1.35f));
                    var driftRad = .18f * activeFocusAngle + backFollow;
                    driftPx = driftRad * o.Rx / MathF.Max(.05f, _next.ArcScale) * (1f - exitEase);
                }

                var nextPaint = new CladdaghLinePaint(rotNext, focusNextOwn + driftPx, MathF.Abs(phase - 2f), 1f, entry,
                    false, false, false, elapsed);
                CladdaghRingText.Paint(canvas, in frame, in s, _next, in nextPaint, _ghostBoost);
            }

            // ---- outgoing line swinging down to the far side
            if (_prev is not null)
            {
                var lineDiff = MathF.Abs(phase);
                var pastFade = FoliaMath.Clamp01(1f - phase);
                if (pastFade > .004f)
                {
                    var prevPaint = new CladdaghLinePaint(rotPrev, _prev.FocusX(pos), lineDiff, pastFade, 1f, false, true,
                        false, elapsed);
                    CladdaghRingText.Paint(canvas, in frame, in s, _prev, in prevPaint, _prev.Long ? .18f : _ghostBoost);
                }
            }

            // ---- the active line
            if (_hasText)
            {
                var activePaint = new CladdaghLinePaint(rotActive, focusActive, MathF.Abs(phase - 1f),
                    phase > 1f ? FoliaMath.Clamp01(2f - phase) : 1f, 1f, true, false, _index == 0 && !s.Reduce, elapsed);
                CladdaghRingText.Paint(canvas, in frame, in s, _active, in activePaint, _activeBoost);
            }

            CladdaghOrrery.PaintForegroundGlints(canvas, in s);
            PaintAuxiliary(canvas, in frame, in s);
        }

        // ------------------------------------------------------------------ auxiliary translation / romanization

        private void PaintAuxiliary(SKCanvas canvas, in FoliaFrame frame, in CladdaghStage s)
        {
            var hasTranslation = _translation is not null;
            var hasRoman = _romanization is not null;
            if (!hasTranslation && !hasRoman) return;
            var k = s.Kit;
            var w = frame.W;
            var h = frame.H;
            var u = s.U;
            var elapsed = (float)frame.ElapsedMs;
            var fade = s.Reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((elapsed + 240f) / 420f));
            fade *= 1f - frame.Exit * .42f;
            if (fade <= .015f) return;

            // bottom anchor: blocks stack upwards from here
            var bottom = h - 24f * u;
            var gap = 7f * u;
            var blocks = new List<(AuxBlock Block, bool Roman, float CenterY, float Top)>(2);
            var cursor = bottom;
            if (_translation is not null)
            {
                var height = _translation.Lines.Length * _translation.LineHeight;
                var top = cursor - height;
                blocks.Add((_translation, false, top + height * .5f, top));
                cursor = top - gap;
            }

            if (_romanization is not null)
            {
                var height = _romanization.Lines.Length * _romanization.LineHeight;
                var top = cursor - height;
                blocks.Add((_romanization, true, top + height * .5f, top));
                cursor = top - gap;
            }

            var topY = blocks.Count > 0 ? blocks[^1].Top : bottom;
            var blockHeight = bottom - topY;
            var blockCenter = topY + blockHeight * .5f;
            var widest = 0f;
            foreach (var item in blocks)
                widest = MathF.Max(widest, item.Block.Width);

            // soft ground and backdrop so the auxiliary copy stays readable over the orbit
            using (var ground = new SKPaint { IsAntialias = true })
            {
                ground.Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * .76f), new SKPoint(0, h),
                    [
                        FoliaMath.WithAlpha(s.Light ? k.Paper : k.Shade, 0f),
                        FoliaMath.WithAlpha(s.Light ? k.Paper : k.Shade, (s.Light ? .52f : .58f) * fade)
                    ], [0, 1], SKShaderTileMode.Clamp);
                canvas.DrawRect(0, h * .76f, w, h * .24f, ground);
            }

            FoliaDecor.TextBackdrop(canvas, frame, w * .5f, blockCenter, MathF.Max(w * .30f, widest * .62f + 96f * u),
                blockHeight * .82f + 24f * u, (s.Light ? .52f : .62f) * fade);

            // little astrolabe ornament above the copy
            var ornY = topY - 13f * u;
            var ornAlpha = fade * (s.Light ? .62f : .72f);
            var ornHalf = MathF.Min(74f * u, MathF.Max(40f * u, widest * .16f));
            using (var orn = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f * u, StrokeCap = SKStrokeCap.Round
                   })
            {
                orn.Color = FoliaMath.WithAlpha(k.Gold, .52f * ornAlpha);
                canvas.DrawLine(s.Cx - ornHalf - 9f * u, ornY, s.Cx - 9f * u, ornY, orn);
                canvas.DrawLine(s.Cx + 9f * u, ornY, s.Cx + ornHalf + 9f * u, ornY, orn);
                orn.Color = FoliaMath.WithAlpha(k.Gold, .40f * ornAlpha);
                canvas.DrawCircle(s.Cx - ornHalf - 16f * u, ornY, 1.7f * u, orn);
                canvas.DrawCircle(s.Cx + ornHalf + 16f * u, ornY, 1.7f * u, orn);
            }

            using (var diamond = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill })
            {
                diamond.Color = FoliaMath.WithAlpha(k.Gold, .86f * ornAlpha);
                using var path = new SKPath();
                var d = 3.6f * u;
                path.MoveTo(s.Cx, ornY - d);
                path.LineTo(s.Cx + d, ornY);
                path.LineTo(s.Cx, ornY + d);
                path.LineTo(s.Cx - d, ornY);
                path.Close();
                canvas.DrawPath(path, diamond);
            }

            foreach (var item in blocks)
            {
                var block = item.Block;
                var spacing = block.Spacing;
                var color = item.Roman
                    ? FoliaMath.Mix(k.Accent, k.Ink, .30f)
                    : FoliaMath.Mix(k.Ink, k.InkSoft, .30f);
                var alpha = (item.Roman ? .86f : .93f) * fade;
                var shadowAlpha = (s.Light ? .62f : .62f) * fade;
                using var shadow = new SKPaint
                {
                    IsAntialias = true, Color = FoliaMath.WithAlpha(s.Light ? k.Paper : k.Shade, shadowAlpha),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, block.Size * .34f)
                };
                using var text = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(color, alpha) };
                var lineHeight = block.LineHeight;
                var top = item.Top;
                for (var i = 0; i < block.Lines.Length; i++)
                {
                    var textLine = block.Lines[i];
                    if (textLine.Length == 0) continue;
                    var centerY = top + (i + .5f) * lineHeight;
                    var tw = block.Font.Measure(textLine, spacing);
                    var x = (w - tw) * .5f;
                    var baseline = block.Font.BaselineAt(centerY);
                    block.Font.Draw(canvas, textLine, x, baseline, shadow, spacing);
                    block.Font.Draw(canvas, textLine, x, baseline, text, spacing);
                }
            }
        }

        public override void Dispose()
        {
            _prev?.Dispose();
            _active.Dispose();
            _next?.Dispose();
            _translation?.Dispose();
            _romanization?.Dispose();
        }
    }

    /// <summary>One auto-fitted, optionally wrapped auxiliary text block (translation or romanization).</summary>
    private sealed class AuxBlock : IDisposable
    {
        private AuxBlock(FoliaText font, string[] lines, float size, float spacing, float width)
        {
            Font = font;
            Lines = lines;
            Size = size;
            Spacing = spacing;
            Width = width;
            LineHeight = size * 1.42f;
        }

        public FoliaText Font { get; }
        public string[] Lines { get; }
        public float Size { get; }
        public float Spacing { get; }
        public float Width { get; }
        public float LineHeight { get; }

        public static AuxBlock? Create(Typeface typeface, FontWeight weight, string text, float startSize, float maxWidth,
            float spacingEm, float minSize, int maxLines)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var tokens = Tokenize(text);
            var size = MathF.Max(minSize, startSize);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var font = new FoliaText(typeface, size, weight);
                var spacing = size * spacingEm;
                var lines = Pack(tokens, font, spacing, maxWidth);
                var widest = 0f;
                foreach (var line in lines) widest = MathF.Max(widest, font.Measure(line, spacing));
                if (lines.Count == 0)
                {
                    font.Dispose();
                    return null;
                }

                if ((lines.Count <= maxLines && widest <= maxWidth + .5f) || size <= minSize + .01f)
                {
                    return new AuxBlock(font, lines.ToArray(), size, spacing, widest);
                }

                font.Dispose();
                var shrink = MathF.Min(widest > maxWidth ? maxWidth / widest : 1f, lines.Count > maxLines ? .86f : 1f);
                size = MathF.Max(minSize, size * shrink * .98f);
            }

            return null;
        }

        private static List<string> Tokenize(string text)
        {
            var tokens = new List<string>();
            var word = new StringBuilder();
            var spaces = new StringBuilder();

            void FlushWord()
            {
                if (word.Length > 0)
                {
                    tokens.Add(word.ToString());
                    word.Clear();
                }
            }

            void FlushSpaces()
            {
                if (spaces.Length > 0)
                {
                    tokens.Add(spaces.ToString());
                    spaces.Clear();
                }
            }

            var elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                if (string.IsNullOrWhiteSpace(element))
                {
                    FlushWord();
                    spaces.Append(' ');
                }
                else if (FoliaLine.IsCjkChar(element[0]))
                {
                    FlushWord();
                    FlushSpaces();
                    tokens.Add(element);
                }
                else
                {
                    FlushSpaces();
                    word.Append(element);
                }
            }

            FlushWord();
            FlushSpaces();
            return tokens;
        }

        private static List<string> Pack(List<string> tokens, FoliaText font, float spacing, float maxWidth)
        {
            var lines = new List<string>();
            var line = new StringBuilder();
            foreach (var token in tokens)
            {
                var isSpace = string.IsNullOrWhiteSpace(token);
                if (line.Length == 0 && isSpace) continue;
                var candidate = line.ToString() + token;
                if (line.Length > 0 && !isSpace && font.Measure(candidate, spacing) > maxWidth)
                {
                    lines.Add(line.ToString().TrimEnd());
                    line.Clear();
                    line.Append(token);
                }
                else
                {
                    line.Clear();
                    line.Append(candidate);
                }
            }

            if (line.Length > 0) lines.Add(line.ToString().TrimEnd());
            return lines;
        }

        public void Dispose() => Font.Dispose();
    }
}
