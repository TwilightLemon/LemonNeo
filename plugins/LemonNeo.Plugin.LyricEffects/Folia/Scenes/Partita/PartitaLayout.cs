using System.Text;
using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 云阶 / Partita typeface policy: the stage is typeset like a printed score, so the big stepped rows use a Song /
/// Mincho style serif when the machine has one and fall back to whatever lyric typeface the app supplied otherwise.
/// </summary>
internal static class PartitaTypefaces
{
    private static readonly string[] SerifFamilies =
    [
        "Noto Serif SC", "Source Han Serif SC", "Source Han Serif CN", "Noto Serif JP", "Songti SC",
        "STSong", "SimSun", "Yu Mincho", "MS Mincho", "FangSong"
    ];

    private static readonly string[] SerifHints =
    [
        "serif", "song", "mincho", "ming", "宋", "楷", "明朝", "fangsong", "仿宋", "georgia", "times", "garamond",
        "cambria", "palatino", "book antiqua"
    ];

    private static bool _probed;
    private static string? _serif;

    public static string Resolve(string userFamily)
    {
        if (LooksLikeSerif(userFamily)) return userFamily;
        if (!_probed)
        {
            _probed = true;
            _serif = Probe();
        }

        return _serif ?? userFamily;
    }

    private static string? Probe()
    {
        var style = new SKFontStyle((SKFontStyleWeight)700, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        foreach (var name in SerifFamilies)
        {
            try
            {
                var typeface = SKFontManager.Default.MatchFamily(name, style);
                if (typeface is not null && string.Equals(typeface.FamilyName, name, StringComparison.OrdinalIgnoreCase))
                    return name;
            }
            catch
            {
                // Family lookup is best effort; the next candidate may still resolve.
            }
        }

        return null;
    }

    private static bool LooksLikeSerif(string family)
    {
        if (string.IsNullOrWhiteSpace(family)) return false;
        var lower = family.ToLowerInvariant();
        foreach (var hint in SerifHints)
            if (lower.Contains(hint, StringComparison.Ordinal))
                return true;
        return false;
    }
}

/// <summary>One visible stepped row of the staircase: a run of whole layout units with its own indent and guide.</summary>
internal sealed class PartitaRow
{
    public int Index { get; init; }
    public int FirstGlyph { get; init; }
    public int LastGlyph { get; init; }
    public int GlyphCount { get; init; }
    public float RowScale { get; init; }
    public float Em { get; init; }
    public float RawWidth { get; init; }
    public float TextWidth { get; init; }
    public float CenterX { get; set; }
    public float CenterY { get; init; }
    public float GuideX0 { get; set; }
    public float GuideX1 { get; set; }
    public float TickX { get; set; }
    public bool TickLeft { get; init; }
    public bool Hero { get; init; }
    public double RevealStartMs { get; set; }
    public double FirstStartMs { get; init; }
    public double LastEndMs { get; init; }
    public float Phase { get; init; }
    public float LineY => CenterY + Em * .625f;
}

internal sealed class PartitaAuxText : IDisposable
{
    public required FoliaText Font { get; init; }
    public required string Text { get; init; }
    public required float LetterSpacing { get; init; }
    public required float Width { get; init; }
    public required float BaselineY { get; init; }

    public void Dispose() => Font.Dispose();
}

/// <summary>
/// Immutable layout of one lyric line: the shaped serif line, the unit/row plan, every row's settled geometry and
/// the cached ghost / auxiliary typefaces. Built on the UI thread in Prepare and only read while painting.
/// </summary>
internal sealed class PartitaLayout : IDisposable
{
    private PartitaLayout()
    {
    }

    public required FoliaText Font { get; init; }
    public required FoliaLine Line { get; init; }
    public required float BaseSize { get; init; }
    public required List<PartitaRow> Rows { get; init; }
    public required int[] UnitOrdinal { get; init; }
    public required int[] UnitSize { get; init; }
    public required int[] GlyphRow { get; init; }
    public required float BlockCenterX { get; init; }
    public required float BlockCenterY { get; init; }
    public required float BlockTop { get; init; }
    public required float BlockBottom { get; init; }
    public required Rect Hit { get; init; }
    public required FoliaText? GhostFont { get; init; }
    public required FoliaGlyph[] GhostGlyphs { get; init; }
    public required float GhostSize { get; init; }
    public required float GhostWidth { get; init; }
    public required PartitaAuxText? Translation { get; init; }
    public required PartitaAuxText? Romanization { get; init; }
    public required bool HasAux { get; init; }
    public required float ColumnSpan { get; init; }

    public void Dispose()
    {
        Font.Dispose();
        GhostFont?.Dispose();
        Translation?.Dispose();
        Romanization?.Dispose();
    }

    public static PartitaLayout Build(in FoliaFrame frame)
    {
        var source = frame.Source;
        var text = source.Line.Text ?? string.Empty;
        var family = PartitaTypefaces.Resolve(frame.Typeface.FontFamily.Name);
        var displayTypeface = new Typeface(new FontFamily(family), FontStyle.Normal, FontWeight.Bold);
        var auxTypeface = new Typeface(new FontFamily(family), FontStyle.Normal, FontWeight.Medium);
        var hasAux = !string.IsNullOrWhiteSpace(frame.Translation) || !string.IsNullOrWhiteSpace(frame.Romanization);
        var blockCenterY = frame.H * (hasAux ? .425f : .462f);
        var maxW = frame.W * .84f;
        var maxH = frame.H * .635f;
        var seed = unchecked(frame.Seed * 397 ^ frame.Index * 7919);

        FoliaText? font = null;
        FoliaLine? line = null;
        var rows = new List<PartitaRow>();
        var unitOrdinal = Array.Empty<int>();
        var unitSize = Array.Empty<int>();
        var glyphRow = Array.Empty<int>();
        var baseSize = MathF.Min(frame.H * .195f, frame.W * .16f);
        var span = 0f;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            font?.Dispose();
            font = new FoliaText(displayTypeface, baseSize, FontWeight.Bold);
            line = FoliaLine.Create(source, font, baseSize * .022f, baseSize * .07f);
            var units = BuildUnits(line);
            if (units.Count == 0)
            {
                rows = [];
                break;
            }

            var counts = PlanCounts(line, units, out var heroIndex, out var wordMode);
            rows = CreateRows(frame, line, font, baseSize, units, counts, heroIndex, wordMode, blockCenterY, seed);
            AssignReveals(line, rows);
            unitOrdinal = new int[line.Glyphs.Count];
            unitSize = new int[line.Glyphs.Count];
            glyphRow = new int[line.Glyphs.Count];
            Array.Fill(unitOrdinal, -1);
            Array.Fill(glyphRow, -1);
            FillGlyphMaps(line, units, counts, heroIndex, unitOrdinal, unitSize, glyphRow);

            float minX = float.MaxValue, maxX = float.MinValue, top = float.MaxValue, bottom = float.MinValue;
            foreach (var row in rows)
            {
                minX = MathF.Min(minX, row.GuideX0);
                maxX = MathF.Max(maxX, row.GuideX1);
                top = MathF.Min(top, row.CenterY - row.Em * .5f);
                bottom = MathF.Max(bottom, row.CenterY + row.Em * .5f);
            }

            span = maxX - minX;
            var totalH = bottom - top;
            var widthFit = span > .5f ? maxW / span : 1f;
            var heightFit = totalH > .5f ? maxH / totalH : 1f;
            var fit = MathF.Min(widthFit, heightFit);
            if (fit >= .996f || attempt == 7 || baseSize <= 15f || fit >= 1f)
            {
                var shift = frame.W * .5f - (minX + maxX) * .5f;
                foreach (var row in rows)
                {
                    row.CenterX += shift;
                    row.GuideX0 += shift;
                    row.GuideX1 += shift;
                    row.TickX += shift;
                }

                break;
            }

            baseSize = MathF.Max(14f, baseSize * fit * .985f);
        }

        font ??= new FoliaText(displayTypeface, MathF.Max(14f, baseSize), FontWeight.Bold);
        line ??= FoliaLine.Create(source, font, font.Size * .022f, font.Size * .07f);
        baseSize = font.Size;

        float blockTop, blockBottom, hitX, hitY, hitW, hitH;
        if (rows.Count > 0)
        {
            blockTop = rows[0].CenterY - rows[0].Em * .5f;
            blockBottom = rows[^1].CenterY + rows[^1].Em * .5f;
            var margin = MathF.Max(22f, baseSize * .45f);
            var left = rows.Min(r => r.GuideX0) - margin;
            var right = rows.Max(r => r.GuideX1) + margin;
            hitX = Math.Clamp(left, 0, frame.W);
            hitW = MathF.Max(1f, Math.Clamp(right, 0, frame.W) - hitX);
            hitY = Math.Clamp(blockTop - margin, 0, frame.H);
            hitH = MathF.Max(1f, Math.Clamp(blockBottom + margin, 0, frame.H) - hitY);
        }
        else
        {
            blockTop = frame.H * .36f;
            blockBottom = frame.H * .52f;
            hitX = frame.W * .2f;
            hitY = frame.H * .3f;
            hitW = frame.W * .6f;
            hitH = frame.H * .4f;
        }

        // The ghost echo: one oversized, slightly cropped rendering of the whole line that drifts behind the stair.
        FoliaText? ghostFont = null;
        var ghostGlyphs = Array.Empty<FoliaGlyph>();
        var ghostSize = 0f;
        var ghostWidth = 0f;
        var ghostText = text.Trim();
        if (ghostText.Length > 0 && rows.Count > 0)
        {
            using (var probe = new FoliaText(displayTypeface, 100f, FontWeight.Bold))
            {
                var probeGlyphs = probe.Shape(ghostText, 3f, 6f);
                var width100 = probeGlyphs.Count > 0 ? probeGlyphs[^1].X + probeGlyphs[^1].Advance : 1f;
                ghostSize = FoliaMath.Clamp(frame.W * 1.10f / MathF.Max(1f, width100) * 100f, frame.H * .30f,
                    frame.H * .56f);
            }

            ghostFont = new FoliaText(displayTypeface, ghostSize, FontWeight.Bold);
            var shaped = ghostFont.Shape(ghostText, ghostSize * .03f, ghostSize * .06f);
            ghostGlyphs = shaped.ToArray();
            ghostWidth = ghostGlyphs.Length > 0 ? ghostGlyphs[^1].X + ghostGlyphs[^1].Advance : 0f;
        }

        // Auxiliary lines (translation / romanization) in the same editorial serif, shrink-fitted to the stage.
        PartitaAuxText? translation = null;
        PartitaAuxText? romanization = null;
        var auxSize = Math.Clamp(MathF.Min(frame.W * .0225f, frame.H * .0345f), 14f, 26f);
        var auxMax = frame.W * .82f;
        float transY, romanY;
        if (hasAux)
        {
            var both = !string.IsNullOrWhiteSpace(frame.Translation) && !string.IsNullOrWhiteSpace(frame.Romanization);
            transY = frame.H * (both ? .836f : .862f);
            romanY = frame.H * (both ? .893f : .862f);
            translation = BuildAux(auxTypeface, frame.Translation, auxSize, auxMax, transY, FontWeight.Medium, .035f);
            romanization = BuildAux(auxTypeface, frame.Romanization, auxSize * .72f, auxMax, romanY, FontWeight.Medium,
                .045f);
        }

        return new PartitaLayout
        {
            Font = font,
            Line = line,
            BaseSize = baseSize,
            Rows = rows,
            UnitOrdinal = unitOrdinal,
            UnitSize = unitSize,
            GlyphRow = glyphRow,
            BlockCenterX = frame.W * .5f,
            BlockCenterY = blockCenterY,
            BlockTop = blockTop,
            BlockBottom = blockBottom,
            Hit = new Rect(hitX, hitY, hitW, hitH),
            GhostFont = ghostFont,
            GhostGlyphs = ghostGlyphs,
            GhostSize = ghostSize,
            GhostWidth = ghostWidth,
            Translation = translation,
            Romanization = romanization,
            HasAux = hasAux,
            ColumnSpan = span
        };
    }

    private static PartitaAuxText? BuildAux(Typeface typeface, string? raw, float size, float maxWidth, float baselineY,
        FontWeight weight, float spacingEm)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        var spacing = size * spacingEm;
        var font = new FoliaText(typeface, size, weight);
        var width = font.Measure(text, spacing);
        if (width > maxWidth && width > .5f)
        {
            font.Dispose();
            size = MathF.Max(10f, size * maxWidth / width * .985f);
            spacing = size * spacingEm;
            font = new FoliaText(typeface, size, weight);
            width = font.Measure(text, spacing);
        }

        return new PartitaAuxText
        {
            Font = font,
            Text = text,
            LetterSpacing = spacing,
            Width = width,
            BaselineY = baselineY
        };
    }

    private readonly record struct Unit(int First, int Last, int Visible, double StartMs, double EndMs, float RawWidth);

    private static Unit MakeUnit(FoliaLine line, int first, int last)
    {
        var glyphs = line.Glyphs;
        var visible = 0;
        var start = double.MaxValue;
        var end = double.MinValue;
        for (var i = first; i < last; i++)
        {
            var glyph = glyphs[i];
            if (glyph.IsSpace) continue;
            visible++;
            if (glyph.Timing is { } timing)
            {
                start = Math.Min(start, timing.StartTimeMs);
                end = Math.Max(end, timing.EndTimeMs);
            }
        }

        if (start == double.MaxValue) start = line.StartMs;
        if (end == double.MinValue) end = Math.Max(start + 120d, line.EndMs);
        var width = glyphs[last - 1].X + glyphs[last - 1].Advance - glyphs[first].X;
        return new Unit(first, last, visible, start, end, width);
    }

    private static List<Unit> BuildUnits(FoliaLine line)
    {
        var glyphs = line.Glyphs;
        var raw = new List<Unit>();
        var provider = line.Words;
        if (provider.Count >= 2)
        {
            foreach (var word in provider)
            {
                var first = word.FirstGlyph;
                var last = Math.Min(glyphs.Count, word.FirstGlyph + word.GlyphCount);
                while (first < last && glyphs[first].IsSpace) first++;
                while (last > first && glyphs[last - 1].IsSpace) last--;
                if (last > first) raw.Add(MakeUnit(line, first, last));
            }
        }

        if (raw.Count < 2)
        {
            raw.Clear();
            var i = 0;
            while (i < glyphs.Count)
            {
                if (glyphs[i].IsSpace)
                {
                    i++;
                    continue;
                }

                if (IsCjkGlyph(glyphs[i]))
                {
                    raw.Add(MakeUnit(line, i, i + 1));
                    i++;
                    continue;
                }

                var first = i;
                while (i < glyphs.Count && !glyphs[i].IsSpace && !IsCjkGlyph(glyphs[i])) i++;
                raw.Add(MakeUnit(line, first, i));
            }
        }

        // Sticky punctuation / contractions: punctuation never starts a visual row, apostrophe suffixes stay whole.
        for (var pass = 0; pass < 8 && raw.Count > 1; pass++)
        {
            var merged = false;
            for (var i = 0; i < raw.Count; i++)
            {
                var text = UnitText(glyphs, raw[i]);
                if (IsClosingPunctuationOnly(text) && i > 0)
                {
                    MergeInto(line, raw, i - 1);
                    merged = true;
                    break;
                }

                if (IsOpeningPunctuationOnly(text) && i + 1 < raw.Count)
                {
                    MergeInto(line, raw, i);
                    merged = true;
                    break;
                }
            }

            if (merged) continue;
            for (var i = 0; i + 1 < raw.Count; i++)
            {
                var text = UnitText(glyphs, raw[i]);
                if (EndsWithJoiner(text))
                {
                    MergeInto(line, raw, i);
                    merged = true;
                    break;
                }
            }

            if (!merged) break;
        }

        return raw;
    }

    private static void MergeInto(FoliaLine line, List<Unit> units, int index)
    {
        var first = units[index];
        var second = units[index + 1];
        units[index] = MergeUnits(line, first, second);
        units.RemoveAt(index + 1);
    }

    private static Unit MergeUnits(FoliaLine line, Unit a, Unit b)
    {
        var first = a.First;
        var last = b.Last;
        var glyphs = line.Glyphs;
        while (first < last && glyphs[first].IsSpace) first++;
        while (last > first && glyphs[last - 1].IsSpace) last--;
        return MakeUnit(line, first, last);
    }

    private static string UnitText(IReadOnlyList<FoliaGlyph> glyphs, Unit unit)
    {
        var builder = new StringBuilder(unit.Last - unit.First);
        for (var i = unit.First; i < unit.Last; i++)
            if (!glyphs[i].IsSpace)
                builder.Append(glyphs[i].Text);
        return builder.ToString();
    }

    private static bool IsCjkGlyph(in FoliaGlyph glyph) => glyph.IsCjk;

    private const string ClosingPunctuation = ".,!?;:%)]}>»”’…。，、！？；：）】」』》〉·%‰℃、";
    private const string OpeningPunctuation = "([{<«“‘（【「『《〈$¥€£#@";

    private static bool IsClosingPunctuationOnly(string text)
    {
        if (text.Length == 0) return false;
        foreach (var rune in text.EnumerateRunes())
            if (ClosingPunctuation.IndexOf(rune.ToString(), StringComparison.Ordinal) < 0)
                return false;
        return true;
    }

    private static bool IsOpeningPunctuationOnly(string text)
    {
        if (text.Length == 0) return false;
        foreach (var rune in text.EnumerateRunes())
            if (OpeningPunctuation.IndexOf(rune.ToString(), StringComparison.Ordinal) < 0)
                return false;
        return true;
    }

    private static bool EndsWithJoiner(string text)
    {
        if (text.Length == 0) return false;
        var last = text[^1];
        return last is '\'' or '’' or '-' or '‐' or '‑' or '–';
    }

    /// <summary>Pick how many consecutive units each visible row receives, and which row carries the hero word.</summary>
    private static int[] PlanCounts(FoliaLine line, List<Unit> units, out int heroIndex, out bool wordMode)
    {
        var u = units.Count;
        var g = 0;
        for (var i = 0; i < u; i++) g += units[i].Visible;
        var allSingle = true;
        for (var i = 0; i < u; i++)
            if (units[i].Visible != 1)
            {
                allSingle = false;
                break;
            }

        wordMode = !allSingle;
        int[] counts;
        if (u == 1)
        {
            counts = [1];
        }
        else if (allSingle)
        {
            counts = g switch
            {
                2 => [1, 1],
                3 => [2, 1],
                4 => [2, 1, 1],
                5 => [2, 1, 2],
                6 => [2, 1, 3],
                7 => [2, 1, 1, 3],
                8 => [3, 1, 1, 3],
                9 => [3, 1, 2, 3],
                10 => [4, 1, 2, 3],
                11 => [4, 1, 3, 3],
                12 => [4, 1, 3, 4],
                _ => CjkLongPattern(g)
            };
        }
        else if (u <= 4)
        {
            counts = new int[u];
            Array.Fill(counts, 1);
        }
        else
        {
            counts = u switch
            {
                5 => [1, 2, 1, 1],
                6 => [1, 2, 1, 2],
                7 => [2, 2, 1, 2],
                _ => BalanceByWidth(units)
            };
        }

        // A single-glyph row is the natural oversized display note; English / multi-char units pick their hero by word.
        if (!wordMode)
        {
            heroIndex = counts.Length >= 2 ? 1 : 0;
        }
        else
        {
            var rowVisible = new int[counts.Length];
            var rowUnits = new int[counts.Length];
            var cursor = 0;
            var cjkUnits = 0;
            var glyphs = line.Glyphs;
            for (var i = 0; i < counts.Length; i++)
            {
                for (var k = 0; k < counts[i]; k++)
                {
                    var unit = units[cursor + k];
                    rowVisible[i] += unit.Visible;
                    for (var gi = unit.First; gi < unit.Last; gi++)
                    {
                        if (glyphs[gi].IsSpace) continue;
                        if (glyphs[gi].IsCjk) cjkUnits++;
                        break;
                    }
                }

                rowUnits[i] = counts[i];
                cursor += counts[i];
            }

            var cjkDominant = cjkUnits * 2 >= u;
            heroIndex = -1;
            var best = 0f;
            for (var i = 0; i < counts.Length; i++)
            {
                if (rowUnits[i] != 1) continue;
                var score = cjkDominant ? -rowVisible[i] : rowVisible[i];
                if (heroIndex < 0 || score > best + .001f ||
                    (MathF.Abs(score - best) <= .001f && i == 1 && heroIndex != 1))
                {
                    best = score;
                    heroIndex = i;
                }
            }

            if (heroIndex < 0)
            {
                var fewest = int.MaxValue;
                for (var i = 0; i < counts.Length; i++)
                {
                    if (rowVisible[i] < fewest)
                    {
                        fewest = rowVisible[i];
                        heroIndex = i;
                    }
                }
            }

            if (heroIndex < 0) heroIndex = 0;
        }

        return counts;
    }

    private static int[] CjkLongPattern(int g)
    {
        // Long lines keep the single oversized hinge in the second row and keep the other three rows near each other.
        var remaining = g - 1;
        var a = (remaining + 2) / 3;
        var b = (remaining + 1) / 3;
        var c = remaining / 3;
        if (a < 1) a = 1;
        if (b < 1) b = 1;
        if (c < 1) c = 1;
        return [a, 1, b, c];
    }

    private static int[] BalanceByWidth(List<Unit> units)
    {
        const int rows = 4;
        var count = units.Count;
        var prefix = new float[count + 1];
        for (var i = 0; i < count; i++) prefix[i + 1] = prefix[i] + units[i].RawWidth;
        var dp = new float[rows + 1, count + 1];
        var cut = new int[rows + 1, count + 1];
        for (var r = 0; r <= rows; r++)
        for (var i = 0; i <= count; i++)
            dp[r, i] = float.MaxValue;
        dp[0, 0] = 0;
        for (var r = 1; r <= rows; r++)
        {
            for (var i = r; i <= count; i++)
            {
                for (var k = r - 1; k < i; k++)
                {
                    if (dp[r - 1, k] >= float.MaxValue * .5f) continue;
                    var cost = MathF.Max(dp[r - 1, k], prefix[i] - prefix[k]);
                    if (cost < dp[r, i] - .001f)
                    {
                        dp[r, i] = cost;
                        cut[r, i] = k;
                    }
                }
            }
        }

        var counts = new int[rows];
        var end = count;
        for (var r = rows; r >= 1; r--)
        {
            var start = cut[r, end];
            counts[r - 1] = end - start;
            end = start;
        }

        return counts;
    }

    private static List<PartitaRow> CreateRows(in FoliaFrame frame, FoliaLine line, FoliaText font, float baseSize,
        List<Unit> units, int[] counts, int heroIndex, bool wordMode, float blockCenterY, int seed)
    {
        var glyphs = line.Glyphs;
        var w = frame.W;
        var rows = new List<PartitaRow>(counts.Length);
        var rowFirstUnit = new int[counts.Length];
        var rowLastUnit = new int[counts.Length];
        var rowVisible = new int[counts.Length];
        var rowScale = new float[counts.Length];
        var unitCursor = 0;
        var totalScale = 0f;
        for (var i = 0; i < counts.Length; i++)
        {
            rowFirstUnit[i] = unitCursor;
            rowLastUnit[i] = unitCursor + counts[i] - 1;
            var visible = 0;
            for (var u = rowFirstUnit[i]; u <= rowLastUnit[i]; u++) visible += units[u].Visible;
            rowVisible[i] = visible;
            unitCursor += counts[i];
            rowScale[i] = RowScaleFor(visible, i == heroIndex, wordMode, seed, i);
            totalScale += rowScale[i];
        }

        var gap = baseSize * .15f;
        var totalH = baseSize * totalScale + gap * Math.Max(0, counts.Length - 1);
        var cursorY = blockCenterY - totalH * .5f;
        for (var i = 0; i < counts.Length; i++)
        {
            var firstUnit = rowFirstUnit[i];
            var lastUnit = rowLastUnit[i];
            var visible = rowVisible[i];
            var firstGlyph = units[firstUnit].First;
            var lastGlyph = units[lastUnit].Last;
            var scale = rowScale[i];
            var em = baseSize * scale;
            var rawWidth = glyphs[lastGlyph - 1].X + glyphs[lastGlyph - 1].Advance - glyphs[firstGlyph].X;
            var textWidth = rawWidth * scale;
            var tickLeft = i % 2 == 0;
            var sign = tickLeft ? -1f : 1f;
            var h = FoliaMath.Hash(seed + i * 71, 13);
            var isHero = i == heroIndex;
            var stagger = counts.Length == 1
                ? 0f
                : sign * w * (.046f + .034f * h) * (isHero ? 1.10f : 1f);
            var centerX = w * .5f + stagger;
            var centerY = cursorY + em * .5f;
            cursorY += em + gap;
            var pad = em * .24f;
            float gx0, gx1;
            if (tickLeft)
            {
                gx0 = centerX - textWidth * .5f - pad * .82f;
                gx1 = centerX + textWidth * .5f + pad * 1.18f;
            }
            else
            {
                gx0 = centerX - textWidth * .5f - pad * .82f;
                gx1 = MathF.Max(centerX + textWidth * .5f + pad * 1.18f, gx0 + w * .235f);
            }

            var start = units[firstUnit].StartMs;
            var end = units[lastUnit].EndMs;
            if (end <= start + 60d) end = start + 60d;
            rows.Add(new PartitaRow
            {
                Index = i,
                FirstGlyph = firstGlyph,
                LastGlyph = lastGlyph,
                GlyphCount = visible,
                RowScale = scale,
                Em = em,
                RawWidth = rawWidth,
                TextWidth = textWidth,
                CenterX = centerX,
                CenterY = centerY,
                GuideX0 = gx0,
                GuideX1 = gx1,
                TickX = tickLeft ? gx0 : gx1,
                TickLeft = tickLeft,
                Hero = isHero,
                FirstStartMs = start,
                LastEndMs = end,
                Phase = FoliaMath.Hash(seed + i * 97, 23) * FoliaMath.Tau + i * .9f
            });
        }

        return rows;
    }

    private static float RowScaleFor(int visible, bool hero, bool wordMode, int seed, int index)
    {
        var h = FoliaMath.Hash(seed + index * 53, 29);
        var count = Math.Max(1, visible);
        if (hero)
        {
            return count <= 1 ? 1.34f : count <= 2 ? 1.29f : count <= 4 ? 1.21f : count <= 6 ? 1.19f : count <= 9 ? 1.15f : 1.12f;
        }

        return count <= 1
            ? 1.06f
            : count <= 2
                ? 1.0f + h * .025f
                : count <= 4
                    ? .955f + h * .045f
                    : count <= 7
                        ? .935f + h * .035f
                        : .90f + h * .035f;
    }

    private static void AssignReveals(FoliaLine line, List<PartitaRow> rows)
    {
        var lineStart = line.StartMs;
        var previous = lineStart - 420d;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // Rows enter as their first word is about to be sung, but never later than a short stepped cascade so the
            // whole staircase is standing within the first second of the line.
            var desired = row.FirstStartMs - 240d;
            var latest = i == 0 ? lineStart - 150d : lineStart + 140d + (i - 1) * 170d;
            var reveal = Math.Min(desired, latest);
            reveal = Math.Max(reveal, previous + 100d);
            row.RevealStartMs = reveal;
            previous = reveal;
        }
    }

    private static void FillGlyphMaps(FoliaLine line, List<Unit> units, int[] counts, int heroIndex, int[] ordinal,
        int[] size, int[] glyphRow)
    {
        var glyphs = line.Glyphs;
        var unitCursor = 0;
        for (var rowIndex = 0; rowIndex < counts.Length; rowIndex++)
        {
            for (var k = 0; k < counts[rowIndex]; k++)
            {
                var unit = units[unitCursor + k];
                for (var g = unit.First; g < unit.Last; g++)
                {
                    if (glyphs[g].IsSpace) continue;
                    ordinal[g] = k;
                    size[g] = unit.Visible;
                    glyphRow[g] = rowIndex;
                }
            }

            unitCursor += counts[rowIndex];
        }
    }
}
