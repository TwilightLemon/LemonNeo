using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LemonNeo.Desktop.Abstractions.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Positions from the final wrapped, aligned and font-fallback-shaped text layout.</summary>
internal sealed record LyricGlyphRun(GlyphRun Source, int Start, Point Baseline, double Height, Matrix Transform)
{
    public static IEnumerable<LyricGlyphRun> Read(TextLayout layout, int offset, Matrix transform)
    {
        var y = 0d;
        foreach (var line in layout.TextLines)
        {
            foreach (var bounds in line.GetTextBounds(line.FirstTextSourceIndex, line.Length))
            foreach (var run in bounds.TextRunBounds)
            {
                if (run.TextRun is not ShapedTextRun shaped || shaped.GlyphRun.GlyphInfos.Count == 0) continue;
                yield return new(shaped.GlyphRun, offset + run.TextSourceCharacterIndex,
                    new Point(run.Rectangle.X, y + line.Baseline), line.Height, transform);
            }
            y += line.Height;
        }
    }

    public int SourceIndex(GlyphInfo glyph) => Start + glyph.GlyphCluster - Source.Metrics.FirstCluster;

    public static List<LyricGlyphFragment>[] Group(IReadOnlyList<LyricGlyphRun> runs, LyricAnimationTiming[] timing)
    {
        var fragments = timing.Select(_ => new List<LyricGlyphFragment>()).ToArray();
        var owners = new int[timing.Sum(t => t.Length)];
        for (var i = 0; i < timing.Length; i++)
            Array.Fill(owners, i, timing[i].Start, timing[i].Length);

        foreach (var run in runs)
        {
            var source = run.Source;
            var glyphs = source.GlyphInfos;
            var x = run.Baseline.X;
            for (var i = 0; i < glyphs.Count;)
            {
                var index = run.SourceIndex(glyphs[i]);
                if ((uint)index >= owners.Length) break; // synthetic end-of-line run
                var owner = owners[index];
                var first = i;
                var advance = 0d;
                while (i < glyphs.Count)
                {
                    var next = run.SourceIndex(glyphs[i]);
                    if ((uint)next >= owners.Length || owners[next] != owner) break;
                    advance += glyphs[i++].GlyphAdvance;
                }

                var group = new GlyphInfo[i - first];
                for (var j = 0; j < group.Length; j++) group[j] = glyphs[first + j];
                var glyphRun = new GlyphRun(source.GlyphTypeface, source.FontRenderingEmSize, source.Characters,
                    group, new Point(x, run.Baseline.Y), source.BiDiLevel);
                var bounds = new Rect(x, run.Baseline.Y - source.Metrics.Baseline, advance, run.Height)
                    .TransformToAABB(run.Transform);
                fragments[owner].Add(new(glyphRun, bounds, run.Transform, !source.IsLeftToRight));
                x += advance;
            }
        }
        return fragments;
    }
}

internal sealed record LyricGlyphFragment(GlyphRun Glyphs, Rect Bounds, Matrix Transform, bool Reverse)
{
    public Rect RasterBounds => Glyphs.InkBounds is { Width: > 0, Height: > 0 } ink
        ? Bounds.Union(ink.TransformToAABB(Transform)) : Bounds;

    public void Draw(DrawingContext context, IBrush? brush)
    {
        if (brush is null) return;
        using (context.PushTransform(Transform)) context.DrawGlyphRun(brush, Glyphs);
    }
}
