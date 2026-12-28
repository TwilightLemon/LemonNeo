using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>A wrapped visual row: glyph range [Start, End) and its measured advance width.</summary>
internal readonly record struct PendoloRow(int Start, int End, float Width);

/// <summary>Greedy grapheme wrapping shared by the active lyric, the ring lines and the subtitle tracks.</summary>
internal static class PendoloTextShaper
{
    public static List<PendoloRow> Wrap(IReadOnlyList<FoliaGlyph> glyphs, float maxWidth)
    {
        var rows = new List<PendoloRow>(4);
        if (glyphs.Count == 0)
        {
            rows.Add(new PendoloRow(0, 0, 0f));
            return rows;
        }

        maxWidth = MathF.Max(24f, maxWidth);
        var rowStart = 0;
        while (rowStart < glyphs.Count)
        {
            while (rowStart < glyphs.Count && IsBreak(glyphs[rowStart])) rowStart++;
            if (rowStart >= glyphs.Count) break;

            var originX = glyphs[rowStart].X;
            var lastSpace = -1;
            var lastCjk = -1;
            var index = rowStart;
            for (; index < glyphs.Count; index++)
            {
                var glyph = glyphs[index];
                if (IsHardBreak(glyph)) break;
                var right = glyph.X + glyph.Advance - originX;
                if (right > maxWidth + 0.01f && index > rowStart) break;
                if (glyph.IsSpace) lastSpace = index;
                else if (glyph.IsCjk) lastCjk = index + 1;
            }

            int end;
            int next;
            if (index < glyphs.Count && IsHardBreak(glyphs[index]))
            {
                end = index;
                next = index + 1;
            }
            else if (index < glyphs.Count && index > rowStart)
            {
                if (lastCjk > rowStart && lastCjk >= lastSpace)
                {
                    // CJK may break between any two graphemes.
                    end = lastCjk;
                    next = lastCjk;
                }
                else if (lastSpace > rowStart)
                {
                    // Break before the last space so Latin words stay whole.
                    end = lastSpace;
                    next = lastSpace + 1;
                }
                else
                {
                    end = index;
                    next = index;
                }
            }
            else
            {
                end = index;
                next = index;
            }

            while (end > rowStart && (glyphs[end - 1].IsSpace || IsHardBreak(glyphs[end - 1]))) end--;
            var width = end > rowStart ? glyphs[end - 1].X + glyphs[end - 1].Advance - originX : 0f;
            rows.Add(new PendoloRow(rowStart, end, MathF.Max(0f, width)));
            rowStart = Math.Max(next, rowStart + 1);
        }

        if (rows.Count == 0) rows.Add(new PendoloRow(0, 0, 0f));
        return rows;
    }

    private static bool IsHardBreak(in FoliaGlyph glyph) => glyph.Text is "\n" or "\r\n" or "\r";

    private static bool IsBreak(in FoliaGlyph glyph) => glyph.IsSpace || IsHardBreak(glyph);
}

/// <summary>Lays glyphs around a circle, each glyph rotated tangentially, for dial captions and arc lettering.</summary>
internal static class PendoloArcText
{
    public static float Measure(FoliaText font, string text, float letterSpacing)
    {
        var glyphs = font.Shape(text, letterSpacing);
        return glyphs.Count == 0 ? 0f : glyphs[^1].X + glyphs[^1].Advance;
    }

    /// <param name="increasing">True for a top arc (text runs with increasing polar angle), false for a bottom arc.</param>
    public static void Draw(SKCanvas canvas, FoliaText font, string text, float cx, float cy, float radius,
        float centerAngle, bool increasing, SKColor color, float alpha, float letterSpacing = 0f)
    {
        if (alpha <= 0.004f || string.IsNullOrEmpty(text)) return;
        var glyphs = font.Shape(text, letterSpacing);
        if (glyphs.Count == 0) return;
        var total = glyphs[^1].X + glyphs[^1].Advance;
        var direction = increasing ? 1f : -1f;
        var baseline = font.BaselineAt(0f);
        using var paint = new SKPaint { IsAntialias = true, Color = PendoloDraw.Alpha(color, alpha) };
        foreach (var glyph in glyphs)
        {
            if (glyph.IsSpace) continue;
            var mid = glyph.X + glyph.Advance * 0.5f;
            var angle = centerAngle + direction * (mid - total * 0.5f) / MathF.Max(1f, radius);
            var x = cx + MathF.Cos(angle) * radius;
            var y = cy + MathF.Sin(angle) * radius;
            var rotation = angle + direction * MathF.PI * 0.5f;
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateRadians(rotation);
            canvas.DrawText(glyph.Text, -glyph.Advance * 0.5f, baseline, glyph.Font, paint);
            canvas.Restore();
        }
    }
}
