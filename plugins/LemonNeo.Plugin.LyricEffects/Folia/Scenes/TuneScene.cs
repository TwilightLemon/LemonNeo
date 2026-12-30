using System.Globalization;
using System.Text;
using Avalonia;
using LemonNeo.Core.Lyrics;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 调谐 / Tune. A terminal-resolution pixel world painted cell by cell on opaque theme paper: a low-res character and
/// light grid rendered as crisp glyphs and block pixels, four seed-picked scenes (a paper plane over a moonlit lake,
/// lantern hills, a rainy cosy room and a snowy campfire) joined by a scan-line dissolve. The little traveler walks,
/// types, listens, pours tea, plays guitar, warms up and leaps on the beat / the sung grapheme; pixel-font lyric
/// banners drift in from the right in lanes, each grapheme lighting up in gold with a bloom and a spark as it is
/// sung, while a bottom pixel caption carries the translation and romanization.
/// </summary>
internal sealed class TuneScene : IFoliaScene
{
    private TuneEngine? _engine;
    private TuneArt? _art;
    // UI-thread scratch only. A queued draw can outlive any number of subsequent Prepare calls.
    private readonly List<TuneLayoutItem> _layout = new(32);
    private LayoutKey _key;
    private readonly List<TuneArt> _retired = [];

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var (cols, rows) = Metrics(frame.W, frame.H);
        var planKey = PlanKey(frame.Source.Lines, cols, rows, frame.Seed, frame.Text.Length);
        if (_engine is null || !string.Equals(_engine.Key, planKey, StringComparison.Ordinal))
            _engine = new TuneEngine(planKey, TunePlan.Build(frame.Source.Lines, cols, rows, TunePixelFont.Instance));
        var key = new LayoutKey(frame.Index, frame.Text, frame.Source.Lines.Count, planKey, frame.Translation,
            frame.Romanization, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H));
        if (_art is null || key != _key)
        {
            if (_art is not null)
            {
                _retired.Add(_art);
                if (_retired.Count > 8)
                {
                    _retired[0].Dispose();
                    _retired.RemoveAt(0);
                }
            }

            _art = new TuneArt(frame, _engine.Plan);
            _key = key;
        }

        var now = frame.PositionMs / 1000d;
        _engine.Plan.Layout(now, frame.Index, _layout);
        var layout = _layout.ToArray();
        _art.AddTargets(layout, frame.W, frame.H, targets);
        return new TuneFrameArt(_art, layout);
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
        foreach (var art in _retired) art.Dispose();
        _retired.Clear();
        _layout.Clear();
        _engine = null;
    }

    private readonly record struct LayoutKey(int Index, string Text, int LineCount, string PlanKey, string? Translation,
        string? Romanization, int Width, int Height);

    private static (int Cols, int Rows) Metrics(float width, float height)
    {
        var cell = MathF.Max(width / 380f, MathF.Max(height / 360f, MathF.Min(width, height) / 120f));
        cell = MathF.Max(cell, .5f);
        var cols = Math.Clamp((int)MathF.Round(width / cell), 64, 320);
        var rows = Math.Clamp((int)MathF.Round(height / (2f * cell)), 28, 140);
        return (cols, rows);
    }

    private static string PlanKey(IReadOnlyList<LyricsLine> lines, int cols, int rows, int seed, int textLength)
    {
        var builder = new StringBuilder(lines.Count * 48 + 32);
        builder.Append(cols).Append('x').Append(rows).Append('#').Append(seed).Append('#').Append(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            builder.Append('|').Append(line.Text).Append('@').Append(line.EffectiveStartTimeMs).Append('-')
                .Append(line.EffectiveEndTimeMs);
            if (line.Words is { Count: > 0 } words)
            {
                builder.Append('w');
                foreach (var word in words) builder.Append(word.Text).Append(':').Append(word.StartTimeMs).Append('-').Append(word.EndTimeMs).Append(',');
            }
        }

        _ = textLength;
        return builder.ToString();
    }

    private sealed class TuneEngine(string key, TunePlan plan)
    {
        public string Key { get; } = key;
        public TunePlan Plan { get; } = plan;
    }

    private sealed class AuxLine
    {
        public List<TuneGlyph> Glyphs { get; } = [];
        public List<int> Offsets { get; } = [];
        public int Width { get; set; }
    }

    private sealed class AuxBlock
    {
        public List<AuxLine> Lines { get; } = [];
        public int Pixel { get; init; }
        public bool Roman { get; init; }
        public int Width { get; set; }
        public int Height => Lines.Count == 0 ? 0 : Lines.Count * (14 * Pixel + 2 * Pixel) - 2 * Pixel;
    }

    // Each draw owns the exact banner positions used for hit testing. Only the compositor
    // touches the cached grids, sprite, mask and raster in TuneArt.
    private sealed class TuneFrameArt(TuneArt art, TuneLayoutItem[] layout) : FoliaArt
    {
        public override void Paint(SKCanvas canvas, in FoliaFrame frame) => art.Paint(canvas, in frame, layout);
    }

    private sealed class TuneArt : IDisposable
    {
        private const float SparkLife = .5f;

        private readonly TunePlan _plan;
        private readonly int _index;
        private readonly int _seed;
        private readonly int _rotation;
        private readonly int _scene;
        private readonly int _previousScene;
        private readonly int _variant;
        private readonly double _lineStart;
        private readonly double _lineEnd;
        private readonly double _prevLineStart;
        private readonly double _prevLineEnd;
        private readonly TuneGrid _grid;
        private readonly TuneGrid _oldGrid;
        private readonly TuneRaster _raster;
        private readonly byte[] _clear;
        private readonly uint[] _sprite = new uint[48 * 48];
        private readonly AuxBlock? _translation;
        private readonly AuxBlock? _romanization;

        public TuneArt(in FoliaFrame frame, TunePlan plan)
        {
            _plan = plan;
            _index = frame.Index;
            _seed = frame.Seed;
            _rotation = (frame.Seed & 0x7fffffff) % 4;
            _scene = ((frame.Index % 4) + _rotation) & 3;
            _previousScene = frame.Index > 0 ? (((frame.Index - 1) % 4) + _rotation) & 3 : _scene;
            _variant = (frame.Index / 4) & 1;
            var lines = frame.Source.Lines;
            (_lineStart, _lineEnd) = TunePlan.Bounds(lines, frame.Index);
            if (frame.Index > 0) (_prevLineStart, _prevLineEnd) = TunePlan.Bounds(lines, frame.Index - 1);
            else (_prevLineStart, _prevLineEnd) = (_lineStart, _lineEnd);
            _grid = new TuneGrid(plan.Cols, plan.Rows);
            _oldGrid = new TuneGrid(plan.Cols, plan.Rows);
            _raster = new TuneRaster(plan.Cols, plan.Rows);
            _clear = new byte[plan.Cols * plan.Rows];
            _translation = BuildAux(frame.Translation, frame, TuneTint.Ink, isRoman: false);
            _romanization = BuildAux(frame.Romanization, frame, TuneTint.Accent, isRoman: true);
        }

        // ---------------------------------------------------------------- hit target

        public void AddTargets(ReadOnlySpan<TuneLayoutItem> layout, float width, float height,
            List<(Rect Area, int Index)> targets)
        {
            var cw = width / _plan.Cols;
            var ch = height / _plan.Rows;
            var before = targets.Count;
            foreach (var entry in layout)
            {
                var banner = entry.Banner;
                if (banner.LineIndex != _index || entry.Left + banner.Width <= 0) continue;
                var left = MathF.Max(0, entry.Left * cw - 4);
                var top = MathF.Max(0, banner.Y * ch - 4);
                var right = MathF.Min(width, (entry.Left + banner.Width) * cw + 4);
                var bottom = MathF.Min(height, (banner.Y + _plan.Height) * ch + 4);
                targets.Add((new Rect(left, top, right - left, bottom - top), _index));
            }

            if (targets.Count == before)
            {
                // The banner has not entered yet (or already left). Aim at its lanes.
                var top = _plan.TopRow * ch;
                var bottom = MathF.Min(height, (_plan.TopRow + _plan.Lanes * _plan.Pitch) * ch);
                targets.Add((new Rect(0, top, width, bottom - top), _index));
            }
        }

        // ---------------------------------------------------------------- paint

        public void Paint(SKCanvas canvas, in FoliaFrame frame, ReadOnlySpan<TuneLayoutItem> layout)
        {
            try
            {
                PaintCore(canvas, in frame, layout);
            }
            catch (Exception ex)
            {
                // The compositor invokes this outside the presenter's guarded Render call; report and keep the
                // previous clean stage rather than taking the render thread down.
                System.Diagnostics.Trace.TraceWarning("Tune scene paint failed: {0}", ex);
            }
        }

        private void PaintCore(SKCanvas canvas, in FoliaFrame frame, ReadOnlySpan<TuneLayoutItem> layout)
        {
            var width = frame.W;
            var height = frame.H;
            var cols = _plan.Cols;
            var rows = _plan.Rows;
            var now = frame.PositionMs / 1000d;
            var tints = TuneTints.Build(frame.Palette);
            var reduce = frame.ReduceMotion;

            BuildClearMask(layout);

            var local = (float)Math.Max(0d, now - _lineStart);
            var wordAge = _plan.ActiveLetterAge(_index, now);
            var ambient = reduce ? .62f : (float)frame.Time;
            var stageLocal = reduce ? 0f : local;
            var state = TuneStage.Evaluate(_scene, _variant, ambient, stageLocal, wordAge < 0 ? -1f : (float)wordAge,
                frame.Audio, reduce, frame.Seed, cols, rows);
            TuneWorld.Draw(_grid, state, tints, frame.Audio);

            var transition = reduce ? 1f : Transition(in frame);
            if (transition < 1f && _index > 0)
            {
                var oldLocal = (float)Math.Max(0d, now - _prevLineStart);
                var oldWordAge = _plan.ActiveLetterAge(_index - 1, now);
                var oldVariant = ((_index - 1) / 4) & 1;
                var oldState = TuneStage.Evaluate(_previousScene, oldVariant, ambient, reduce ? 0f : oldLocal,
                    oldWordAge < 0 ? -1f : (float)oldWordAge, frame.Audio, reduce, frame.Seed, cols, rows);
                TuneWorld.Draw(_oldGrid, oldState, tints, frame.Audio);
                MergeWipe(_grid, _oldGrid, _seed, transition);
            }

            _raster.Render(_grid, tints, frame.Palette, _clear);
            _raster.Draw(canvas, width, height);

            TuneActor.Draw(canvas, state, width, height, _sprite, frame.Palette);
            PaintLyrics(canvas, frame, now, tints, state.Excite, layout);
            PaintAux(canvas, frame);
        }

        private float Transition(in FoliaFrame frame)
        {
            if (_index <= 0 || _scene == _previousScene) return 1f;
            var elapsed = frame.ElapsedMs;
            var p = Math.Clamp((float)((elapsed + 30d) / 680d), 0f, 1f);
            return p * p * (3 - 2 * p);
        }

        private void BuildClearMask(ReadOnlySpan<TuneLayoutItem> layout)
        {
            Array.Clear(_clear);
            var cols = _plan.Cols;
            var rows = _plan.Rows;
            foreach (var entry in layout)
            {
                var banner = entry.Banner;
                var x0 = Math.Max(0, (int)MathF.Floor(entry.Left) - 1);
                var x1 = Math.Min(cols, (int)MathF.Ceiling(entry.Left + banner.Width) + 2);
                var y0 = Math.Max(0, banner.Y - 1);
                var y1 = Math.Min(rows, banner.Y + _plan.Height + 1);
                for (var y = y0; y < y1; y++)
                {
                    var rowBase = y * cols;
                    for (var x = x0; x < x1; x++) _clear[rowBase + x] = 1;
                }
            }
        }

        private static void MergeWipe(TuneGrid target, TuneGrid old, int seed, float progress)
        {
            var cols = target.Cols;
            var rows = target.Rows;
            for (var y = 0; y < rows; y++)
            {
                var band = y / (float)rows * .65f;
                for (var x = 0; x < cols; x++)
                {
                    var threshold = TuneNoise.Hash(x / 3, y, seed + 977) * .35f + band;
                    if (threshold < progress) continue;
                    target.CopyCell(old, x, y);
                    if (threshold - progress < .018f && ((x + y) & 1) == 0)
                        target.Set(x, y, TuneAtlas.Checker, .58f, TuneTint.Warm);
                }
            }
        }

        // ---------------------------------------------------------------- lyric banners

        private void PaintLyrics(SKCanvas canvas, in FoliaFrame frame, double now, TuneTints tints, float energy,
            ReadOnlySpan<TuneLayoutItem> layout)
        {
            var palette = frame.Palette;
            var reduce = frame.ReduceMotion;
            var width = frame.W;
            var height = frame.H;
            var cols = _plan.Cols;
            var rows = _plan.Rows;
            var cw = width / cols;
            var ch = height / rows;
            var ink = palette.Ink;
            var gold = palette.Gold;
            var accent = palette.Accent;
            var unsung = FoliaMath.Mix(palette.Ink, palette.Paper, frame.Light ? .18f : .24f);
            var currentBanner = _plan.CurrentBanner(_index, now);
            var activeWord = ActiveWord(currentBanner, now);

            using var crisp = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
            using var glowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(2f, ch * .52f))
            };

            foreach (var entry in layout)
            {
                var banner = entry.Banner;
                var activeLine = banner.LineIndex == _index;
                var isCurrent = entry.Current;
                var x0 = entry.Left * cw;
                var yBase = banner.Y * ch;
                var bannerWidth = banner.Width * cw;
                var bannerHeight = _plan.Height * ch;
                var alpha = entry.Alpha;
                if (isCurrent)
                {
                    var pulse = reduce ? 0f : energy;
                    FoliaDecor.TextBackdrop(canvas, frame, x0 + bannerWidth * .5f, yBase + bannerHeight * .46f,
                        MathF.Max(bannerWidth * .68f, ch * 14f), bannerHeight * 1.35f, frame.Light ? .26f : .46f);
                    FoliaDraw.Radial(canvas, x0 + bannerWidth * .5f, yBase + bannerHeight * .46f, MathF.Max(bannerWidth * .46f, ch * 9f),
                        gold, (.055f + pulse * .045f) * (frame.Light ? .65f : 1f), .46f);
                }

                var letters = banner.Letters;
                for (var i = 0; i < letters.Length; i++)
                {
                    var letter = letters[i];
                    if (letter.Space) continue;
                    var lit = letter.StartMs <= now;
                    var age = now - letter.StartMs;
                    var hot = activeWord >= 0 && letter.Word == activeWord && lit;
                    var reach = lit ? FoliaMath.Smooth((float)Math.Clamp((age + .04d) / .12d, 0d, 1d)) : 0f;
                    SKColor color;
                    float letterAlpha;
                    float glow;
                    if (activeLine)
                    {
                        var reached = hot ? accent : gold;
                        color = FoliaMath.Mix(unsung, reached, reach);
                        letterAlpha = alpha * FoliaMath.Lerp(isCurrent ? .76f : .66f, 1f, reach);
                        glow = lit ? (.24f * reach + (hot ? .26f + .14f * energy : .1f)) : 0f;
                        if (!reduce && age >= 0 && age < SparkLife)
                            glow += (float)(1d - age / SparkLife) * .75f;
                        glow *= alpha;
                    }
                    else
                    {
                        color = FoliaMath.Mix(unsung, FoliaMath.Mix(ink, gold, .5f), lit ? .55f : 0f);
                        letterAlpha = alpha * (lit ? .50f : .34f);
                        glow = 0f;
                    }

                    if (letterAlpha <= .004f) continue;

                    // The newest grapheme pops up a little and carries a spark.
                    var pop = 0f;
                    if (activeLine && !reduce && lit && age >= 0 && age < .22d)
                        pop = (float)(1d - age / .22d);
                    pop *= pop;
                    var lift = pop * ch * .42f;

                    if (glow > .025f && (!reduce || isCurrent))
                    {
                        glowPaint.Color = FoliaMath.WithAlpha(hot ? accent : gold, FoliaMath.Clamp01(glow * (frame.Light ? .62f : .78f)));
                        DrawGlyph(canvas, letter, x0, yBase, cw, ch, lift, glowPaint);
                    }

                    crisp.Color = FoliaMath.WithAlpha(color, FoliaMath.Clamp01(letterAlpha));
                    DrawGlyph(canvas, letter, x0, yBase, cw, ch, lift, crisp);
                }

                // A little four-point spark and ring where the newest grapheme just lit up.
                if (activeLine && !reduce)
                {
                    var spark = NewestLit(letters, now);
                    if (spark >= 0)
                    {
                        var age = now - letters[spark].StartMs;
                        var k = (float)Math.Clamp(1d - age / SparkLife, 0d, 1d);
                        if (k > .02f)
                        {
                            var sx = x0 + (letters[spark].Offset + letters[spark].Width + 1.2f) * cw;
                            var sy = yBase + (1.1f + (1 - k) * .9f) * ch;
                            var arm = MathF.Max(3f, cw * (.6f + .7f * k));
                            var thick = MathF.Max(2f, MathF.Round(cw * .34f));
                            glowPaint.Color = FoliaMath.WithAlpha(palette.Gold, FoliaMath.Clamp01(k * .7f * alpha * (frame.Light ? .7f : 1f)));
                            DrawSpark(canvas, sx, sy, arm + thick, thick, glowPaint);
                            crisp.Color = FoliaMath.WithAlpha(FoliaMath.Mix(palette.Ink, palette.Gold, .6f + .4f * k), FoliaMath.Clamp01(k * alpha));
                            DrawSpark(canvas, sx, sy, arm, thick, crisp);
                        }
                    }
                }
            }
        }

        private static void DrawGlyph(SKCanvas canvas, TuneLetter letter, float x0, float yBase, float cw, float ch, float lift,
            SKPaint paint)
        {
            var runs = letter.Glyph.Runs;
            var origin = x0 + letter.Offset * cw;
            for (var r = 0; r < runs.Length; r++)
            {
                var run = runs[r];
                var rx0 = origin + run.Col * cw;
                var rx1 = rx0 + run.Len * cw;
                float top;
                float bottom;
                var rowTop = yBase + run.Row * ch - lift;
                if (run.Part == TuneGlyphRun.Both)
                {
                    top = rowTop;
                    bottom = rowTop + ch;
                }
                else if (run.Part == TuneGlyphRun.Top)
                {
                    top = rowTop;
                    bottom = rowTop + ch * .5f;
                }
                else
                {
                    top = rowTop + ch * .5f;
                    bottom = rowTop + ch;
                }

                var px0 = (int)MathF.Round(rx0);
                var px1 = (int)MathF.Round(rx1);
                var py0 = (int)MathF.Round(top);
                var py1 = (int)MathF.Round(bottom);
                if (px1 > px0 && py1 > py0) canvas.DrawRect(px0, py0, px1 - px0, py1 - py0, paint);
            }
        }

        private static void DrawSpark(SKCanvas canvas, float cx, float cy, float arm, float thick, SKPaint paint)
        {
            var half = thick * .5f;
            canvas.DrawRect(MathF.Round(cx - arm), MathF.Round(cy - half), MathF.Round(arm * 2f), MathF.Round(thick), paint);
            canvas.DrawRect(MathF.Round(cx - half), MathF.Round(cy - arm), MathF.Round(thick), MathF.Round(arm * 2f), paint);
        }

        private static int ActiveWord(TuneBanner? banner, double now)
        {
            if (banner is null) return -1;
            foreach (var letter in banner.Letters)
            {
                if (letter.Space) continue;
                if (letter.StartMs <= now && now < letter.EndMs) return letter.Word;
            }

            return -1;
        }

        private static int NewestLit(TuneLetter[] letters, double now)
        {
            var best = -1;
            var bestStart = double.NegativeInfinity;
            for (var i = 0; i < letters.Length; i++)
            {
                var letter = letters[i];
                if (letter.Space) continue;
                if (letter.StartMs <= now && letter.StartMs > bestStart)
                {
                    bestStart = letter.StartMs;
                    best = i;
                }
            }

            return best;
        }

        // ---------------------------------------------------------------- auxiliary caption (pixel font)

        private static AuxBlock? BuildAux(string? text, in FoliaFrame frame, TuneTint tint, bool isRoman)
        {
            _ = tint;
            if (string.IsNullOrWhiteSpace(text)) return null;
            var font = TunePixelFont.Instance;
            var maxWidth = frame.W * .82f;
            var pixel = isRoman ? Math.Clamp((int)MathF.Round(frame.H / 300f), 2, 3) : Math.Clamp((int)MathF.Round(frame.H / 240f), 2, 4);
            if (frame.W < 900) pixel = Math.Max(2, pixel - 0);
            while (pixel > 1)
            {
                var trial = WrapAux(text, font, pixel, maxWidth);
                if (trial.Lines.Count <= 3) return trial;
                pixel--;
            }

            return WrapAux(text, font, 1, maxWidth);
        }

        private static AuxBlock WrapAux(string text, TunePixelFont font, int pixel, float maxWidth)
        {
            var spacing = pixel;
            var block = new AuxBlock { Pixel = pixel, Roman = false };
            var line = new AuxLine();
            var x = 0;
            var maxLine = 0;
            foreach (var rune in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
            {
                if (Rune.IsControl(rune)) continue;
                var glyph = font.Get(rune.Value);
                var space = Rune.IsWhiteSpace(rune);
                if (space)
                {
                    if (line.Glyphs.Count == 0) continue;
                    x += glyph.Width * pixel + spacing;
                    continue;
                }

                var glyphWidth = glyph.Width * pixel;
                if (line.Glyphs.Count > 0 && x + glyphWidth > maxWidth)
                {
                    line.Width = x - spacing;
                    maxLine = Math.Max(maxLine, line.Width);
                    block.Lines.Add(line);
                    line = new AuxLine();
                    x = 0;
                }

                line.Glyphs.Add(glyph);
                line.Offsets.Add(x);
                x += glyphWidth + spacing;
            }

            if (line.Glyphs.Count > 0)
            {
                line.Width = x - spacing;
                maxLine = Math.Max(maxLine, line.Width);
                block.Lines.Add(line);
            }

            block.Width = maxLine;
            return block;
        }

        private void PaintAux(SKCanvas canvas, in FoliaFrame frame)
        {
            if (_translation is null && _romanization is null) return;
            var reduce = frame.ReduceMotion;
            var fade = reduce ? 1f : FoliaMath.Smooth(FoliaMath.Clamp01((float)((frame.ElapsedMs - 100d) / 420d)));
            fade *= 1f - frame.Exit * .55f;
            if (fade <= .01f) return;

            var palette = frame.Palette;
            var width = frame.W;
            var height = frame.H;
            var padX = MathF.Max(12f, MathF.Round(height * .019f));
            var padY = MathF.Max(6f, MathF.Round(height * .011f));
            var gap = MathF.Max(4f, MathF.Round(height * .008f));
            var accentW = MathF.Max(3f, MathF.Round(height * .005f));
            var accentGap = MathF.Max(7f, MathF.Round(height * .012f));
            var textW = MathF.Max(_translation?.Width ?? 0, _romanization?.Width ?? 0);
            var textH = (_romanization?.Height ?? 0) + (_translation is not null && _romanization is not null ? gap : 0) + (_translation?.Height ?? 0);
            var pillW = MathF.Min(width - 16f, textW + padX * 2f + accentW + accentGap);
            var pillH = textH + padY * 2f;
            var pillX = (width - pillW) * .5f;
            var pillY = height - MathF.Max(14f, height * .028f) - pillH;

            using (var fill = new SKPaint
                   {
                       IsAntialias = true,
                       Color = FoliaMath.WithAlpha(frame.Light ? FoliaMath.Mix(palette.Paper, SKColors.White, .62f)
                           : FoliaMath.Mix(palette.Paper, SKColors.Black, .46f), .84f * fade)
                   })
            {
                canvas.DrawRoundRect(new SKRect(pillX, pillY, pillX + pillW, pillY + pillH), 7f, 7f, fill);
            }

            using (var border = new SKPaint
                   {
                       IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f,
                       Color = FoliaMath.WithAlpha(FoliaMath.Mix(palette.Ink, palette.Paper, .52f), .62f * fade)
                   })
            {
                canvas.DrawRoundRect(new SKRect(pillX + .5f, pillY + .5f, pillX + pillW - .5f, pillY + pillH - .5f), 7f, 7f, border);
            }

            // Pixel accent tick on the left edge of the caption.
            using (var tick = new SKPaint { IsAntialias = false, Color = FoliaMath.WithAlpha(palette.Accent, .95f * fade) })
            {
                var tickH = MathF.Max(8f, MathF.Round(pillH * .42f));
                canvas.DrawRect(MathF.Round(pillX + padX * .72f), MathF.Round(pillY + (pillH - tickH) * .5f), MathF.Round(accentW),
                    MathF.Round(tickH), tick);
            }

            var contentX = pillX + padX + accentW + accentGap;
            var contentW = pillW - padX * 2f - accentW - accentGap;
            var y = MathF.Round(pillY + padY);
            if (_romanization is not null)
            {
                PaintAuxBlock(canvas, _romanization, contentX + (contentW - _romanization.Width) * .5f, y,
                    FoliaMath.WithAlpha(palette.Accent, .96f * fade));
                y += _romanization.Height + gap;
            }

            if (_translation is not null)
            {
                PaintAuxBlock(canvas, _translation, contentX + (contentW - _translation.Width) * .5f, y,
                    FoliaMath.WithAlpha(FoliaMath.Mix(palette.Ink, palette.Paper, .08f), .96f * fade));
            }
        }

        private static void PaintAuxBlock(SKCanvas canvas, AuxBlock block, float x, float top, SKColor color)
        {
            using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill, Color = color };
            var pixel = block.Pixel;
            var lineStep = 14 * pixel + 2 * pixel;
            for (var li = 0; li < block.Lines.Count; li++)
            {
                var line = block.Lines[li];
                var lineTop = top + li * lineStep;
                for (var gi = 0; gi < line.Glyphs.Count; gi++)
                {
                    var glyph = line.Glyphs[gi];
                    var gx = x + line.Offsets[gi];
                    foreach (var run in glyph.Runs)
                    {
                        var rx = gx + run.Col * pixel;
                        var ry = lineTop + (run.Row * 2 + (run.Part == TuneGlyphRun.Bottom ? 1 : 0)) * pixel;
                        var rh = run.Part == TuneGlyphRun.Both ? 2 * pixel : pixel;
                        canvas.DrawRect(MathF.Round(rx), MathF.Round(ry), run.Len * pixel, rh, paint);
                    }
                }
            }
        }

        public void Dispose()
        {
            _raster.Dispose();
        }
    }
}
