using System.Globalization;
using System.Text;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia;

/// <summary>A shaped grapheme with its measured advance and optional karaoke timing.</summary>
internal readonly record struct FoliaGlyph(
    string Text,
    int Start,
    int Length,
    float X,
    float Advance,
    float Width,
    bool IsSpace,
    bool IsCjk,
    SKFont Font,
    LyricAnimationTiming? Timing = null)
{
    public float CenterX => X + Advance * .5f;
}

/// <summary>A word or whitespace-delimited token in a shaped line.</summary>
internal sealed class FoliaWord
{
    public required string Text { get; init; }
    public required int FirstGlyph { get; init; }
    public required int GlyphCount { get; init; }
    public required float X { get; init; }
    public required float Width { get; init; }
    public required double StartMs { get; init; }
    public required double EndMs { get; init; }
}

/// <summary>
/// Skia text shaping for a single typeface size. It shapes one grapheme at a time so each glyph can carry its own
/// karaoke timing, rotation and glow while keeping fallback coverage for characters the lyric font lacks.
/// </summary>
internal sealed class FoliaText : IDisposable
{
    private readonly Dictionary<SKTypeface, SKFont> _fallbackFonts = new();
    private readonly SKTypeface _typeface;
    private readonly SKFont _font;
    private readonly SKPaint _measurePaint = new();

    public FoliaText(Typeface typeface, float size, FontWeight weight = FontWeight.Medium)
    {
        Size = MathF.Max(1, size);
        Weight = weight;
        var family = typeface.FontFamily.Name;
        var skWeight = (SKFontStyleWeight)Math.Clamp((int)weight, 100, 900);
        SKTypeface? resolved = null;
        var families = new List<string>(7);
        if (!string.IsNullOrWhiteSpace(family) && !string.Equals(family, "$Default", StringComparison.OrdinalIgnoreCase))
            families.Add(family);
        // The host's default FontFamily can be an unresolved "$Default"; pick a CJK-capable lyric face in that case.
        families.AddRange(["Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC",
            "Source Han Sans SC", "Segoe UI"]);
        foreach (var candidate in families)
        {
            try
            {
                var match = SKFontManager.Default.MatchFamily(candidate,
                    new SKFontStyle(skWeight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));
                if (match is null) continue;
                resolved = match;
                if (match.GetGlyph('星') != 0 || match.GetGlyph('A') != 0) break;
            }
            catch
            {
                // Try the next candidate family.
            }
        }

        _typeface = resolved ?? SKTypeface.Default;
        _font = CreateFont(_typeface);
        _fallbackFonts[_typeface] = _font;
        var metrics = _font.Metrics;
        Ascent = metrics.Ascent;
        Descent = metrics.Descent;
        LineHeight = MathF.Max(Size, Descent - Ascent);
    }

    public float Size { get; }
    public FontWeight Weight { get; }
    public float Ascent { get; }
    public float Descent { get; }
    public float LineHeight { get; }
    public SKFont Font => _font;
    public SKTypeface Typeface => _typeface;

    /// <summary>The baseline that vertically centres the font's em box on <paramref name="centerY"/>.</summary>
    public float BaselineAt(float centerY) => centerY - (Ascent + Descent) * .5f;

    public float Measure(string text, float letterSpacing = 0)
    {
        var total = 0f;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            total += ResolveFont(element).MeasureText(element, _measurePaint) + letterSpacing;
        }

        return MathF.Max(0, total - (text.Length > 0 ? letterSpacing : 0));
    }

    public IReadOnlyList<FoliaGlyph> Shape(string text, float letterSpacing = 0, float wordSpacing = 0)
    {
        var glyphs = new List<FoliaGlyph>(text.Length);
        var x = 0f;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var start = elements.ElementIndex;
            var font = ResolveFont(element);
            var measured = MathF.Max(0, font.MeasureText(element, _measurePaint));
            var space = string.IsNullOrWhiteSpace(element);
            var advance = measured + letterSpacing + (space ? wordSpacing : 0);
            glyphs.Add(new FoliaGlyph(element, start, element.Length, x, advance, measured, space,
                IsCjk(element), font));
            x += advance;
        }

        return glyphs;
    }

    public void Draw(SKCanvas canvas, string text, float x, float baseline, SKPaint paint, float letterSpacing = 0,
        float wordSpacing = 0)
    {
        foreach (var glyph in Shape(text, letterSpacing, wordSpacing))
            if (!glyph.IsSpace)
                canvas.DrawText(glyph.Text, x + glyph.X, baseline, glyph.Font, paint);
    }

    public void DrawGlyph(SKCanvas canvas, in FoliaGlyph glyph, float x, float baseline, SKPaint paint)
    {
        if (!glyph.IsSpace) canvas.DrawText(glyph.Text, x, baseline, glyph.Font, paint);
    }

    private SKFont ResolveFont(string element)
    {
        if (element.Length == 0 || element[0] <= 0x7f) return _font;
        if (!Rune.TryGetRuneAt(element, 0, out var rune)) return _font;
        if (_font.GetGlyph(rune.Value) != 0) return _font;
        SKTypeface? fallback = null;
        try
        {
            fallback = SKFontManager.Default.MatchCharacter(rune.Value);
        }
        catch
        {
            fallback = null;
        }

        if (fallback is null) return _font;
        if (!_fallbackFonts.TryGetValue(fallback, out var font))
        {
            font = CreateFont(fallback);
            _fallbackFonts[fallback] = font;
        }

        return font;
    }

    private SKFont CreateFont(SKTypeface typeface) =>
        new(typeface, Size)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.None,
            LinearMetrics = true
        };

    private static bool IsCjk(string element)
    {
        if (element.Length == 0 || !Rune.TryGetRuneAt(element, 0, out var rune)) return false;
        var value = rune.Value;
        return value is >= 0x1100 and <= 0x11FF or >= 0x2E80 and <= 0x312F or >= 0x3130 and <= 0x318F or
            >= 0x31A0 and <= 0x31BF or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x9FFF or
            >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or >= 0xF900 and <= 0xFAFF or
            >= 0xFF00 and <= 0xFFDC or >= 0x1B000 and <= 0x1B16F or >= 0x20000 and <= 0x323AF;
    }

    public void Dispose()
    {
        // Intentionally does not free the native Skia objects here.
        //
        // Avalonia records our custom draw operation and replays it on the compositor thread, possibly after the
        // UI thread has already switched scenes, changed the active line or detached the stage. FoliaText instances
        // are referenced by those recorded operations (through the scene's art snapshot), so eagerly disposing their
        // SKFont/SKPaint/SKTypeface here is a native use-after-free and crashes the process inside Skia (0xc0000005).
        // SkiaSharp's wrappers own finalizers: keeping them alive until the last draw operation is released lets the
        // GC reclaim them safely instead.
    }
}

/// <summary>A shaped lyric line with word grouping and grapheme-level karaoke timings.</summary>
internal sealed class FoliaLine
{
    private FoliaLine(string text, FoliaText font, IReadOnlyList<FoliaGlyph> glyphs, float width, double startMs,
        double endMs)
    {
        Text = text;
        Font = font;
        Glyphs = glyphs;
        Width = width;
        StartMs = startMs;
        EndMs = endMs;
    }

    public string Text { get; }
    public FoliaText Font { get; }
    public IReadOnlyList<FoliaGlyph> Glyphs { get; }
    public IReadOnlyList<FoliaWord> Words { get; private set; } = [];
    public float Width { get; }
    public double StartMs { get; }
    public double EndMs { get; }
    public double DurationMs => Math.Max(1, EndMs - StartMs);

    public static FoliaLine Create(in LyricEffectFrame source, FoliaText font, float letterSpacing = 0,
        float wordSpacing = 0)
    {
        var line = source.Line;
        var text = line.Text ?? string.Empty;
        var start = line.EffectiveStartTimeMs ?? source.LineStartTimeMs ?? source.PositionMs;
        var nextStart = source.Index + 1 < source.Lines.Count
            ? source.Lines[source.Index + 1].EffectiveStartTimeMs
            : null;
        var end = line.EffectiveEndTimeMs ?? source.LineEndTimeMs ?? nextStart ??
            start + Math.Max(2400, text.Length * 210d);
        if (end <= start) end = start + Math.Max(1800, text.Length * 180d);

        var baseGlyphs = font.Shape(text, letterSpacing, wordSpacing);
        var advances = new Dictionary<int, double>(text.Length);
        foreach (var glyph in baseGlyphs)
        {
            var unit = glyph.Text.Length > 0 ? glyph.Advance / glyph.Text.Length : 0;
            for (var i = 0; i < glyph.Text.Length; i++) advances[glyph.Start + i] = unit;
        }

        var words = line.Words is { Count: > 0 } provided
            ? provided
            : SynthesizeWords(text, start, end);
        var multiplier = source.LongWordDurationMultiplier > .01 ? source.LongWordDurationMultiplier : 2;
        var timings = words.Count > 0
            ? LyricAnimationTiming.Create(words, multiplier, advances, source.RomanizedIntervals)
            : [];
        var byStart = new Dictionary<int, LyricAnimationTiming>();
        foreach (var timing in timings) byStart.TryAdd(timing.Start, timing);
        var glyphs = new List<FoliaGlyph>(baseGlyphs.Count);
        foreach (var glyph in baseGlyphs)
        {
            byStart.TryGetValue(glyph.Start, out var timing);
            glyphs.Add(glyph with { Timing = timing });
        }

        var width = glyphs.Count == 0 ? 0 : glyphs[^1].X + glyphs[^1].Advance;
        var shaped = new FoliaLine(text, font, glyphs, width, start, end);
        shaped.Words = GroupWords(shaped, text, glyphs, words);
        return shaped;
    }

    /// <summary>The visible glyph range [from, to) and its measured width.</summary>
    public (int From, int To, float Width) Range(float x0, float x1, bool includeWhitespace = false)
    {
        var from = -1;
        var to = -1;
        for (var i = 0; i < Glyphs.Count; i++)
        {
            var glyph = Glyphs[i];
            if (!includeWhitespace && glyph.IsSpace) continue;
            var right = glyph.X + glyph.Advance;
            if (right <= x0) continue;
            if (glyph.X >= x1) break;
            if (from < 0) from = i;
            to = i + 1;
        }

        if (from < 0) return (0, 0, 0);
        return (from, to, Glyphs[to - 1].X + Glyphs[to - 1].Advance - Glyphs[from].X);
    }

    /// <summary>Collapse whitespace inside a glyph range to its visible text.</summary>
    public string TextOf(int from, int to)
    {
        if (from >= to) return string.Empty;
        var builder = new StringBuilder();
        for (var i = Math.Max(0, from); i < Math.Min(to, Glyphs.Count); i++) builder.Append(Glyphs[i].Text);
        return builder.ToString().Trim();
    }

    public float WidthOf(int from, int to)
    {
        if (from >= to || from < 0 || to > Glyphs.Count) return 0;
        return Glyphs[to - 1].X + Glyphs[to - 1].Advance - Glyphs[from].X;
    }

    public static bool IsCjkChar(char value) => value is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7FF'
        or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFDC';

    /// <summary>Sample the shared glow-word envelope for a glyph at <paramref name="positionMs"/>.</summary>
    public static (float Highlight, float Lift, float Glow, float Scale) Sample(in FoliaGlyph glyph, double positionMs)
    {
        return glyph.Timing is { } timing
            ? SampleFloat(timing.Sample(positionMs))
            : (0, 0, 0, 1);
    }

    private static (float Highlight, float Lift, float Glow, float Scale) SampleFloat(
        (double Highlight, double Lift, double Glow, double Scale) sample) =>
        ((float)sample.Highlight, (float)sample.Lift, (float)sample.Glow, (float)sample.Scale);

    private static List<LyricsWord> SynthesizeWords(string text, double start, double end)
    {
        var words = new List<LyricsWord>();
        if (string.IsNullOrWhiteSpace(text)) return words;
        var elements = StringInfo.GetTextElementEnumerator(text);
        var tokenStart = -1;
        var tokenEnd = -1;
        var pending = new List<(int Start, int Length)>();
        void Flush()
        {
            if (pending.Count == 0) return;
            var token = text[tokenStart..tokenEnd];
            words.Add(new LyricsWord(token, (int)Math.Round(start), (int)Math.Round(end)));
            pending.Clear();
            tokenStart = -1;
        }

        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var startIndex = elements.ElementIndex;
            if (string.IsNullOrWhiteSpace(element))
            {
                if (tokenStart >= 0)
                {
                    tokenEnd = startIndex;
                    Flush();
                }

                continue;
            }

            if (tokenStart < 0) tokenStart = startIndex;
            tokenEnd = startIndex + element.Length;
            pending.Add((startIndex, element.Length));
        }

        if (tokenStart >= 0) Flush();
        return words;
    }

    private static List<FoliaWord> GroupWords(FoliaLine line, string text, IReadOnlyList<FoliaGlyph> glyphs,
        IReadOnlyList<LyricsWord> words)
    {
        var result = new List<FoliaWord>(words.Count);
        var search = 0;
        foreach (var word in words)
        {
            var index = word.Text.Length == 0 ? -1 : text.IndexOf(word.Text, search, StringComparison.Ordinal);
            if (index < 0)
            {
                index = word.Text.Length == 0 ? -1 : text.IndexOf(word.Text, StringComparison.Ordinal);
            }

            if (index < 0) continue;
            search = index + word.Text.Length;
            var first = -1;
            var last = -1;
            for (var i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                if (glyph.Start < index) continue;
                if (glyph.Start >= index + word.Text.Length) break;
                if (first < 0) first = i;
                last = i + 1;
            }

            if (first < 0) continue;
            result.Add(new FoliaWord
            {
                Text = word.Text,
                FirstGlyph = first,
                GlyphCount = last - first,
                X = glyphs[first].X,
                Width = glyphs[last - 1].X + glyphs[last - 1].Advance - glyphs[first].X,
                StartMs = word.StartTimeMs,
                EndMs = word.EndTimeMs
            });
        }

        if (result.Count > 0) return result;
        // If provider words do not map back cleanly, expose whitespace tokens so scenes still have word units.
        var tokenFirst = -1;
        var tokenLast = -1;
        for (var i = 0; i < glyphs.Count; i++)
        {
            var glyph = glyphs[i];
            if (glyph.IsSpace)
            {
                Flush();
                continue;
            }

            if (tokenFirst < 0) tokenFirst = i;
            tokenLast = i + 1;
        }

        Flush();
        return result;

        void Flush()
        {
            if (tokenLast <= tokenFirst) return;
            var w = glyphs[tokenLast - 1].X + glyphs[tokenLast - 1].Advance - glyphs[tokenFirst].X;
            result.Add(new FoliaWord
            {
                Text = line.TextOf(tokenFirst, tokenLast),
                FirstGlyph = tokenFirst,
                GlyphCount = tokenLast - tokenFirst,
                X = glyphs[tokenFirst].X,
                Width = w,
                StartMs = line.StartMs + (glyphs[tokenFirst].X / MathF.Max(1, line.Width)) * line.DurationMs,
                EndMs = line.StartMs + ((glyphs[tokenLast - 1].X + glyphs[tokenLast - 1].Advance) / MathF.Max(1, line.Width)) * line.DurationMs
            });
            tokenFirst = -1;
            tokenLast = -1;
        }
    }
}

/// <summary>Shared glyph painting for karaoke typography: unreached ink, reached glow and the classic lift envelope.</summary>
internal static class FoliaGlow
{
    public static void DrawGlyph(SKCanvas canvas, in FoliaGlyph glyph, float x, float baseline, double positionMs,
        FoliaPalette palette, float alpha = 1f, float glowScale = 1f, float liftScale = 1f, float reachBias = 0f,
        float scaleBoost = 1f, SKColor? reachOverride = null, SKColor? baseOverride = null, bool crispGlow = true)
    {
        if (glyph.IsSpace) return;
        var (highlight, lift, glow, scale) = FoliaLine.Sample(glyph, positionMs);
        highlight = FoliaMath.Clamp01(highlight + reachBias);
        var reach = FoliaMath.Smooth(highlight);
        var baseColor = baseOverride ?? palette.InkSoft;
        var reachColor = reachOverride ?? palette.Gold;
        var color = FoliaMath.Mix(baseColor, reachColor, reach);
        var finalAlpha = alpha * FoliaMath.Lerp(.74f, 1f, reach);
        if (finalAlpha <= .004f) return;

        var scaleValue = 1 + (scale - 1) * scaleBoost + lift * liftScale * .06f;
        var y = baseline - lift * liftScale * glyph.Font.Size * .95f;
        var cx = x + glyph.Advance * .5f;
        var isTransformed = MathF.Abs(scaleValue - 1) > .002f || MathF.Abs(lift) > .002f;

        if (glow > .015f)
            DrawGlow(canvas, glyph, x, y, cx, baseline, scaleValue, isTransformed,
                FoliaMath.WithAlpha(reachColor, .70f * glow * glowScale * alpha), 1f + glow * 3.2f * glyph.Font.Size / 40f,
                glyph.Font.Size * .10f);
        if (crispGlow && reach > .02f)
            DrawGlow(canvas, glyph, x, y, cx, baseline, scaleValue, isTransformed,
                FoliaMath.WithAlpha(reachColor, .28f * reach * glowScale * alpha), 1f,
                glyph.Font.Size * .035f);

        using var paint = new SKPaint { IsAntialias = true, Color = FoliaMath.WithAlpha(color, finalAlpha) };
        if (isTransformed)
        {
            canvas.Save();
            canvas.Translate(cx, y);
            canvas.Scale(scaleValue, scaleValue);
            canvas.Translate(-cx, -y);
            canvas.DrawText(glyph.Text, x, y, glyph.Font, paint);
            canvas.Restore();
        }
        else
        {
            canvas.DrawText(glyph.Text, x, y, glyph.Font, paint);
        }
    }

    private static void DrawGlow(SKCanvas canvas, in FoliaGlyph glyph, float x, float y, float cx, float baseline,
        float scaleValue, bool transformed, SKColor color, float radius, float sigma)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(.1f, sigma))
        };
        canvas.Save();
        if (transformed)
        {
            canvas.Translate(cx, y);
            canvas.Scale(scaleValue, scaleValue);
            canvas.Translate(-cx, -y);
        }

        canvas.DrawText(glyph.Text, x, y, glyph.Font, paint);
        canvas.Restore();
    }
}
