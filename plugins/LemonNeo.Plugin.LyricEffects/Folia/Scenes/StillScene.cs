using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>静止 / Still. A low-distraction presentation of the current and neighbouring lines with no ambient motion.</summary>
internal sealed class StillScene : IFoliaScene
{
    private StillArt? _art;
    private Key _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = new Key(frame.Index, frame.Text, frame.Typeface.FontFamily.Name, (int)frame.Typeface.Weight,
            (int)MathF.Round(frame.W), (int)MathF.Round(frame.H), frame.Translation, frame.Romanization);
        if (_art is null || _key != key)
        {
            _art = new StillArt(frame);
            _key = key;
        }

        targets.Add((_art.Hit, frame.Index));
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
    }

    private readonly record struct Key(int Index, string Text, string Font, int Weight, int Width, int Height,
        string? Translation, string? Romanization);

    private sealed class StillArt : FoliaArt
    {
        private readonly FoliaText _font;
        private readonly FoliaLine _line;
        private readonly float _size;
        private readonly float _centerY;
        private readonly float _baseline;
        private readonly float _left;
        private readonly float _totalWidth;
        private readonly float _maxWidth;
        private FoliaText? _aux;
        private FoliaText? _roman;

        public Rect Hit { get; }

        public StillArt(in FoliaFrame frame)
        {
            var weight = (int)frame.Typeface.Weight >= (int)FontWeight.SemiBold ? frame.Typeface.Weight : FontWeight.SemiBold;
            var typeface = new Typeface(frame.Typeface.FontFamily, frame.Typeface.Style, weight);
            _maxWidth = frame.W * .84f;
            var size = Math.Clamp(MathF.Min(frame.H * (frame.Immersive ? .20f : .16f), frame.W * .12f), 24, 160);
            FoliaText font;
            FoliaLine line;
            float total;
            for (var attempt = 0; ; attempt++)
            {
                font = new FoliaText(typeface, size, weight);
                line = FoliaLine.Create(frame.Source, font, letterSpacing: size * .012f);
                total = line.Width;
                if (total <= _maxWidth || attempt >= 4 || size <= 26)
                {
                    _font = font;
                    _line = line;
                    break;
                }

                size = MathF.Max(24, size * _maxWidth / total * .965f);
                font.Dispose();
            }

            _size = size;
            _centerY = frame.H * (frame.Immersive ? .48f : .46f) - (string.IsNullOrWhiteSpace(frame.Translation) ? 0 : frame.H * .025f);
            _baseline = _font.BaselineAt(_centerY);
            _left = (frame.W - total) * .5f;
            _totalWidth = total;
            Hit = new Rect(Math.Clamp(_left - size * .2f, 0, frame.W), Math.Clamp(_centerY - size, 0, frame.H),
                Math.Min(total + size * .4f, frame.W), Math.Min(size * 2, frame.H));
        }

        public override void Paint(SKCanvas canvas, in FoliaFrame frame)
        {
            var palette = frame.Palette;
            using (var veil = new SKPaint { IsAntialias = true })
            {
                veil.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, frame.H),
                    [FoliaMath.WithAlpha(palette.Paper, frame.Light ? .30f : .34f),
                        FoliaMath.WithAlpha(palette.Paper, frame.Light ? .48f : .52f)],
                    [0, 1], SKShaderTileMode.Clamp);
                canvas.DrawRect(0, 0, frame.W, frame.H, veil);
            }

            FoliaDecor.TextBackdrop(canvas, frame, frame.W * .5f, _centerY, _totalWidth * .56f + _size * 1.4f,
                _size * 1.5f, frame.Light ? .25f : .38f);
            var fade = 1 - frame.Exit * .7f;
            var baseline = _baseline + (frame.ReduceMotion ? 0 : (1 - frame.Enter) * _size * .10f);
            foreach (var glyph in _line.Glyphs)
            {
                if (glyph.IsSpace) continue;
                FoliaGlow.DrawGlyph(canvas, glyph, _left + glyph.X, baseline, frame.PositionMs, palette, fade,
                    glowScale: .55f, liftScale: 0, reachOverride: palette.Gold, baseOverride: palette.Ink);
            }

            var y = MathF.Min(frame.H * .86f, _centerY + _size * 1.25f);
            if (!string.IsNullOrWhiteSpace(frame.Translation))
            {
                var size = Math.Clamp(MathF.Min(frame.W * .024f, frame.H * .036f), 14, 28);
                _aux ??= new FoliaText(frame.Typeface, size, FontWeight.Medium);
                var text = frame.Translation;
                var width = _aux.Measure(text, _aux.Size * .02f);
                if (width > _maxWidth)
                {
                    _aux.Dispose();
                    _aux = new FoliaText(frame.Typeface, _aux.Size * _maxWidth / width * .97f, FontWeight.Medium);
                }

                var textWidth = _aux.Measure(text, _aux.Size * .02f);
                using var paint = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(palette.InkSoft, .92f * fade) };
                _aux.Draw(canvas, text, (frame.W - textWidth) * .5f, _aux.BaselineAt(y), paint, _aux.Size * .02f);
                y -= size * 1.5f;
            }

            if (!string.IsNullOrWhiteSpace(frame.Romanization))
            {
                _roman ??= new FoliaText(frame.Typeface, 16, FontWeight.Medium);
                var textWidth = _roman.Measure(frame.Romanization, 1f);
                using var paint = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(palette.Accent, .7f * fade) };
                _roman.Draw(canvas, frame.Romanization, (frame.W - textWidth) * .5f, _roman.BaselineAt(y), paint, 1f);
            }
        }

        public override void Dispose()
        {
            _font.Dispose();
            _aux?.Dispose();
            _roman?.Dispose();
        }
    }
}
