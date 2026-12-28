using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes.Cadenza;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 心象 / Mindscape (folia-major "cadenza"). The current line is broken into word phrases that are scattered as a
/// loose, tilted field across the stage: lyrics wake one phrase at a time from ink into glowing gold, a halo ring
/// travels between them, giant echo glyphs, halftone dots and translucent geometry drift behind. The scene is a
/// self-contained experimental print world over the shared Folia veil and reacts to bass / beat / word pulses.
/// </summary>
internal sealed class CadenzaScene : IFoliaScene
{
    private readonly List<CadenzaArt> _retired = [];
    private CadenzaArt? _art;
    private LayoutKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = new LayoutKey(frame.Index, frame.Text ?? string.Empty, frame.Typeface.FontFamily.Name,
            (int)frame.Typeface.Weight, (int)frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H),
            frame.Translation, frame.Romanization);
        if (_art is null || _key != key)
        {
            if (_art is not null)
            {
                _retired.Add(_art);
                // Keep a few recently replaced layouts alive for draws still queued on the render thread.
                if (_retired.Count > 4)
                {
                    _retired[0].Dispose();
                    _retired.RemoveAt(0);
                }
            }

            _art = new CadenzaArt(in frame);
            _key = key;
        }

        _art.RegisterTargets(targets);
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
        foreach (var art in _retired) art.Dispose();
        _retired.Clear();
    }

    private readonly record struct LayoutKey(int Index, string Text, string Font, int Weight, int Style, int Width,
        int Height, string? Translation, string? Romanization);

    private sealed class CadenzaArt : FoliaArt
    {
        private readonly CadenzaLayout _layout;
        private readonly CadenzaAtmosphere _atmosphere;
        private readonly int _index;
        private readonly FoliaText? _transFont;
        private readonly FoliaText? _romanFont;
        private readonly string? _transText;
        private readonly string? _romanText;
        private readonly float _transSize;
        private readonly float _romanSize;
        private readonly float _transLetter;
        private readonly float _romanLetter;
        private readonly float _transWidth;
        private readonly float _romanWidth;
        private readonly float _transCenterY;
        private readonly float _romanCenterY;
        private readonly float _ornamentY;
        private readonly float _captionCenterY;
        private readonly float _captionTop;
        private readonly float _captionBottom;
        private readonly float _captionHalfWidth;
        private readonly SKColor _transColor;
        private readonly SKColor _romanColor;

        public CadenzaArt(in FoliaFrame frame)
        {
            _index = frame.Index;
            _layout = CadenzaLayout.Build(in frame);
            _atmosphere = new CadenzaAtmosphere(in frame);

            var w = frame.W;
            var h = frame.H;
            var palette = frame.Palette;
            var light = frame.Light;
            var cool = FoliaMath.ShiftHue(palette.Accent, 168f, light ? .42f : .56f, light ? .43f : .70f);
            _transColor = FoliaMath.Mix(palette.InkSoft, cool, light ? .42f : .64f);
            _romanColor = FoliaMath.Mix(palette.InkSoft, palette.Accent, .48f);
            _transText = string.IsNullOrWhiteSpace(frame.Translation) ? null : frame.Translation.Trim();
            _romanText = string.IsNullOrWhiteSpace(frame.Romanization) ? null : frame.Romanization.Trim();

            var auxBase = Math.Clamp(MathF.Min(w * .0215f, h * .030f), 13f, 23f);
            var maxWidth = w * .82f;
            if (_transText is not null)
            {
                var size = auxBase;
                var letter = size * .035f;
                var font = new FoliaText(frame.Typeface, size, FontWeight.Medium);
                var width = font.Measure(_transText, letter);
                if (width > maxWidth)
                {
                    font.Dispose();
                    size = MathF.Max(10f, auxBase * maxWidth / width * .97f);
                    letter = size * .035f;
                    font = new FoliaText(frame.Typeface, size, FontWeight.Medium);
                    width = font.Measure(_transText, letter);
                }

                _transFont = font;
                _transSize = size;
                _transLetter = letter;
                _transWidth = width;
            }

            if (_romanText is not null)
            {
                var size = auxBase * .68f;
                var letter = size * .05f;
                var font = new FoliaText(frame.Typeface, size, FontWeight.Medium);
                var width = font.Measure(_romanText, letter);
                if (width > maxWidth)
                {
                    font.Dispose();
                    size = MathF.Max(8f, size * maxWidth / width * .97f);
                    letter = size * .05f;
                    font = new FoliaText(frame.Typeface, size, FontWeight.Medium);
                    width = font.Measure(_romanText, letter);
                }

                _romanFont = font;
                _romanSize = size;
                _romanLetter = letter;
                _romanWidth = width;
            }

            var baseY = h * .862f;
            if (_transFont is not null && _romanFont is not null)
            {
                _transCenterY = h * .88f;
                _romanCenterY = _transCenterY - _transSize * 1.42f;
                _ornamentY = _romanCenterY - _romanSize * 1.58f;
            }
            else if (_transFont is not null)
            {
                _transCenterY = baseY;
                _ornamentY = _transCenterY - _transSize * 1.68f;
            }
            else
            {
                _romanCenterY = baseY;
                _ornamentY = _romanCenterY - _romanSize * 1.74f;
            }

            var top = _transFont is not null ? _transCenterY - _transSize * .74f : _romanCenterY - _romanSize * .74f;
            var bottom = _romanFont is not null ? _romanCenterY + _romanSize * .74f : _transCenterY + _transSize * .74f;
            _captionTop = top;
            _captionBottom = bottom;
            _captionCenterY = (top + bottom) * .5f;
            _captionHalfWidth = MathF.Max(_transWidth, _romanWidth) * .5f;
        }

        public void RegisterTargets(List<(Rect Area, int Index)> targets)
        {
            targets.Add((_layout.Hit, _index));
        }

        public override void Paint(SKCanvas canvas, in FoliaFrame frame)
        {
            var w = frame.W;
            var h = frame.H;
            var reduce = frame.ReduceMotion;
            var time = (float)frame.Time;
            var audio = frame.Audio;
            var energy = audio.HasSignal
                ? FoliaMath.Clamp01(audio.Bass * .55f + audio.Beat * .35f + audio.Level * .15f)
                : FoliaMath.Clamp01(audio.WordPulse * .6f);
            var exit = reduce ? 0f : frame.Exit;

            _atmosphere.PaintBase(canvas, frame, _layout);
            FoliaDecor.TextBackdrop(canvas, frame, w * .5f, _layout.FocusY + h * .005f, w * .475f, h * .37f,
                frame.Light ? .26f : .36f);

            // Subtle camera sway: the whole type layer floats a few pixels with a whisper of roll and bass breathing.
            var swayX = reduce ? 0f : MathF.Sin(time * .31f + .8f) * w * .0034f + MathF.Sin(time * .17f + 2.1f) * w * .0014f;
            var swayY = reduce ? 0f : MathF.Cos(time * .27f + .3f) * h * .0042f + MathF.Sin(time * .19f + 1.1f) * h * .0020f;
            var swayRot = reduce ? 0f : MathF.Sin(time * .23f + .5f) * .55f;
            var camScale = reduce ? 1f : 1f + energy * .010f + MathF.Sin(time * .21f + .4f) * .004f;
            var exitScale = 1f + exit * .028f;

            canvas.Save();
            canvas.Translate(w * .5f + swayX, h * .5f + swayY - h * .018f * exit);
            canvas.RotateDegrees(swayRot);
            canvas.Scale(camScale * exitScale, camScale * exitScale);
            canvas.Translate(-w * .5f, -h * .5f);
            CadenzaType.PaintHalos(canvas, frame, _layout, energy);
            CadenzaType.PaintUnits(canvas, frame, _layout, energy);
            CadenzaType.PaintRing(canvas, frame, _layout, energy);
            canvas.Restore();

            PaintCaption(canvas, frame);
            _atmosphere.PaintTicks(canvas, frame);

            if (exit > .01f)
            {
                using var veil = new SKPaint
                {
                    IsAntialias = true,
                    Color = FoliaMath.WithAlpha(frame.Light ? frame.Palette.Paper : frame.Palette.Shade,
                        exit * (frame.Light ? .26f : .34f))
                };
                canvas.DrawRect(0, 0, w, h, veil);
            }
        }

        private void PaintCaption(SKCanvas canvas, in FoliaFrame frame)
        {
            if (_transFont is null && _romanFont is null) return;
            var w = frame.W;
            var h = frame.H;
            var palette = frame.Palette;
            var reduce = frame.ReduceMotion;
            var fade = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)(frame.ElapsedMs + 240d) / 330f));
            fade *= 1f - (reduce ? 0f : frame.Exit * .55f);
            if (fade <= .012f) return;

            var cx = w * .5f;
            var rx = MathF.Min(w * .50f, _captionHalfWidth + w * .10f + 60f);
            var ry = MathF.Max(34f, (_captionBottom - _captionTop) * .5f + MathF.Min(34f, h * .046f));
            FoliaDecor.TextBackdrop(canvas, frame, cx, _captionCenterY, rx, ry, frame.Light ? .70f : .66f);

            if (_ornamentY > 0f)
            {
                var gold = palette.Gold;
                var ornAlpha = fade * (frame.Light ? .78f : .9f);
                var half = MathF.Max(18f, MathF.Min(42f, w * .032f));
                var gap = MathF.Max(9f, h * .014f);
                var lineWidth = MathF.Max(1f, frame.MinSide * .0017f);
                FoliaDraw.Line(canvas, cx - gap - half, _ornamentY, cx - gap, _ornamentY, gold, lineWidth, ornAlpha * .62f);
                FoliaDraw.Line(canvas, cx + gap, _ornamentY, cx + gap + half, _ornamentY, gold, lineWidth, ornAlpha * .62f);
                var r = MathF.Max(3.2f, frame.MinSide * .0052f);
                using var diamond = new SKPath();
                diamond.MoveTo(cx, _ornamentY - r);
                diamond.LineTo(cx + r, _ornamentY);
                diamond.LineTo(cx, _ornamentY + r);
                diamond.LineTo(cx - r, _ornamentY);
                diamond.Close();
                using var dp = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(gold, ornAlpha * .95f) };
                canvas.DrawPath(diamond, dp);
                FoliaDraw.SoftDot(canvas, cx, _ornamentY, r * .55f, palette.Gold, ornAlpha * .35f);
            }

            var shadowColor = frame.Light ? palette.Paper : palette.Shade;
            if (_transFont is not null && _transText is not null)
            {
                var x = cx - _transWidth * .5f;
                var baseline = _transFont.BaselineAt(_transCenterY);
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = FoliaMath.WithAlpha(shadowColor, (frame.Light ? .62f : .72f) * fade),
                           MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.5f, _transSize * .26f))
                       })
                    _transFont.Draw(canvas, _transText, x, baseline + _transSize * .06f, shadow, _transLetter);
                using (var paint = new SKPaint
                       {
                           IsAntialias = true,
                           Color = FoliaMath.WithAlpha(FoliaMath.Mix(_transColor, palette.Ink, .16f), fade * .95f)
                       })
                    _transFont.Draw(canvas, _transText, x, baseline, paint, _transLetter);
            }

            if (_romanFont is not null && _romanText is not null)
            {
                var x = cx - _romanWidth * .5f;
                var baseline = _romanFont.BaselineAt(_romanCenterY);
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = FoliaMath.WithAlpha(shadowColor, (frame.Light ? .55f : .68f) * fade),
                           MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1.2f, _romanSize * .26f))
                       })
                    _romanFont.Draw(canvas, _romanText, x, baseline + _romanSize * .06f, shadow, _romanLetter);
                using (var paint = new SKPaint
                       {
                           IsAntialias = true,
                           Color = FoliaMath.WithAlpha(_romanColor, fade * .86f)
                       })
                    _romanFont.Draw(canvas, _romanText, x, baseline, paint, _romanLetter);
            }
        }

        public override void Dispose()
        {
            _layout.Dispose();
            _transFont?.Dispose();
            _romanFont?.Dispose();
        }
    }
}
