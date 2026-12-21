using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Cadenza;

/// <summary>One scattered word (or 2-3 grapheme CJK phrase) with its stable screen placement and motion seeds.</summary>
internal sealed class CadenzaUnit
{
    public int Order;
    public int FirstGlyph;
    public int LastGlyph;
    public string Text = string.Empty;
    public int Graphemes;
    public bool IsCjk;
    public bool IsParticle;
    public bool IsHero;
    public double StartMs;
    public double EndMs;
    public float BaseWidth;
    public float Scale = 1f;
    public float Width;
    public float Height;
    public float CenterX;
    public float CenterY;
    public float Rotate;
    public float Phase;
    public float WaitRotSign;
    public float EnterRot;
    public float EnterDx;
    public float EnterDy;
    public float DriftX;
    public float DriftY;
    public float PassedRotate;
    public float ExitX;
    public float ExitY;
    public float ExitRotate;
    public float RingX;
    public float RingY;
    public float RingR;
}

/// <summary>A giant low-alpha echo of one of the line's fragments, drifting behind the typography.</summary>
internal readonly record struct CadenzaEcho(
    int UnitIndex, float X, float Y, float Rotate, float Scale, float Phase,
    float FillAlpha, float StrokeAlpha, int Tint, float DriftX, float DriftY);

/// <summary>
/// Deterministic Cadenza layout: splits the line into word units, scatters them across the stage in reading
/// order, wraps dense lines into 2-3 bands, shrinks the base size until every row fits and resolves overlaps.
/// Built once per line on the UI thread; everything here is immutable while a frame is painted.
/// </summary>
internal sealed class CadenzaLayout : IDisposable
{
    private static readonly HashSet<char> PrefixParticles = new("再也都又就才很最不没还和与而或但却把被让给");
    private static readonly HashSet<char> SuffixParticles = new("的了过着得地吗呢吧啊呀哦嘛们");
    private static readonly HashSet<string> StopWords = new(
        "the a an of to in on at and or but for with is are was were be been will has have had that this it its we you they he she as by from into up out so no not".Split(' ',
            StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private static readonly string[] CjkSerifFamilies =
        ["Noto Serif SC", "Noto Serif JP", "Source Han Serif SC", "STSong", "SimSun", "Noto Serif", "Georgia"];

    private static readonly string[] LatinSerifFamilies = ["Georgia", "Cambria", "Noto Serif SC", "Times New Roman"];

    private static readonly float[] BandFactors = [1f, .96f, .90f];
    // Deterministic local search around the cursor: widest horizontal sweep first, then vertical escapes.
    private static readonly float[] PlacementDx = [0f, -.24f, .24f, -.48f, .48f, -.72f, .72f, -.98f, .98f, -1.28f, 1.28f];
    private static readonly float[] PlacementDy = [0f, -.34f, .34f, -.68f, .68f];

    private CadenzaLayout(in FoliaFrame frame, FoliaText font, FoliaLine line, float baseSize, float initialSize, int seed)
    {
        Font = font;
        Line = line;
        BaseSize = baseSize;
        InitialSize = initialSize;
        W = frame.W;
        H = frame.H;
        Units = [];
        Timeline = [];
        Echoes = [];
        Hit = new Rect(W * .12f, H * .24f, W * .76f, H * .48f);
    }

    public FoliaText Font { get; private set; }
    public FoliaLine Line { get; private set; }
    public CadenzaUnit[] Units { get; private set; }
    public CadenzaUnit[] Timeline { get; private set; }
    public CadenzaEcho[] Echoes { get; private set; }
    public float BaseSize { get; private set; }
    public float InitialSize { get; private set; }
    public int Bands { get; private set; }
    public bool HasAux { get; private set; }
    public float FocusY { get; private set; }
    public Rect Hit { get; private set; }
    public float W { get; }
    public float H { get; }

    public static CadenzaLayout Build(in FoliaFrame frame)
    {
        var text = frame.Text ?? string.Empty;
        var cjkLine = ContainsCjk(text);
        var hasAux = !string.IsNullOrWhiteSpace(frame.Translation) || !string.IsNullOrWhiteSpace(frame.Romanization);
        var initialSize = Math.Clamp(MathF.Min(frame.W * .080f, frame.H * .142f), 34f, 106f);
        var seed = unchecked(frame.Seed * 31 + frame.Index * 7919 + 101);
        var typeface = ResolveTypeface(frame, cjkLine);

        // Measure once at the initial size; glyph advances scale linearly with the font size, so the fit loop can
        // work on ratios without re-shaping the line for every attempt.
        var probeFont = new FoliaText(typeface, initialSize, FontWeight.Bold);
        var probeLine = FoliaLine.Create(frame.Source, probeFont,
            letterSpacing: cjkLine ? 0f : initialSize * .012f, wordSpacing: cjkLine ? 0f : initialSize * .07f);
        var units = BuildUnits(probeLine, cjkLine, seed);
        var n = units.Length;

        var initial = initialSize;
        var bandCount = n <= 6 ? 1 : n <= 11 ? 2 : 3;
        if (n <= 1) bandCount = 1;
        // Dense lines start a little smaller so the extra bands still read as one composition.
        var densityPenalty = MathF.Min(MathF.Max(0, n - 7) * 1.2f, 10f);
        initial = MathF.Max(30f, initial - densityPenalty);
        var baseSize = initial * BandFactors[bandCount - 1];

        AssignEmphasis(units, cjkLine, seed);
        if (units.Length > 9)
        {
            // Dense lines trade some of the playful size/rotation spread for legibility and clean separation.
            var damp = units.Length > 13 ? .42f : .58f;
            foreach (var unit in units)
            {
                unit.Rotate *= damp;
                unit.Scale = 1f + (unit.Scale - 1f) * damp;
            }

            if (!cjkLine)
            {
                // Very long Latin lines become a clean, readable poem block instead of a scrambled word cloud.
                foreach (var unit in units)
                {
                    unit.Rotate = 0f;
                    unit.Scale = 1f;
                    unit.IsHero = false;
                }
            }
        }

        var focusY = frame.H * (hasAux ? .452f : .478f);
        var top = frame.H * .13f;
        var bottom = frame.H * (hasAux ? .78f : .85f);
        var innerL = frame.W * .112f;
        var innerR = frame.W * .888f;
        var innerW = innerR - innerL;
        var gapMul = cjkLine ? .40f : .34f;
        if (n > 9) gapMul = cjkLine ? .54f : .82f;

        CadenzaUnit[][] rows = [];
        for (var attempt = 0; attempt < 48; attempt++)
        {
            rows = SplitRows(units, bandCount, out var widest);
            var required = RowRequired(widest, baseSize, initialSize, gapMul);
            var ratio = required > .0001f ? innerW / required : 1f;
            if (ratio >= .985f) break;

            var canUpgrade = bandCount < 3 && n >= 4 && bandCount < (n <= 6 ? 2 : n <= 11 ? 3 : 4);
            if (canUpgrade)
            {
                var threshold = bandCount == 1 ? .80f : .82f;
                if (baseSize * ratio < initial * threshold)
                {
                    bandCount++;
                    baseSize = initial * BandFactors[bandCount - 1];
                    continue;
                }
            }

            baseSize = MathF.Max(24f, baseSize * MathF.Min(.955f, ratio * .985f));
        }

        var ctor = new CadenzaLayout(in frame, probeFont, probeLine, baseSize, initial, seed)
        {
            Bands = bandCount,
            HasAux = hasAux,
            FocusY = focusY
        };

        // Shape the line at the final size so every glyph carries its real advance and timing.
        var finalFont = new FoliaText(typeface, baseSize, FontWeight.Bold);
        var finalLine = FoliaLine.Create(frame.Source, finalFont,
            letterSpacing: cjkLine ? 0f : baseSize * .012f, wordSpacing: cjkLine ? 0f : baseSize * .07f);
        ctor.Font = finalFont;
        ctor.Line = finalLine;
        foreach (var unit in units)
        {
            unit.BaseWidth = finalLine.WidthOf(unit.FirstGlyph, unit.LastGlyph);
            unit.Width = unit.BaseWidth * unit.Scale;
            unit.Height = baseSize * unit.Scale * (unit.IsCjk ? .98f : .92f);
        }

        var finalRows = SplitRows(units, bandCount, out _);
        ctor.Place(units, finalRows, baseSize, gapMul, focusY, top, bottom, innerL, innerR, seed);
        ctor.Units = units;
        ctor.Timeline = [.. units.OrderBy(u => u.StartMs).ThenBy(u => u.Order)];
        ctor.Echoes = BuildEchoes(units, ctor, frame, baseSize, seed);
        ctor.Hit = BuildHit(units, frame.W, frame.H, baseSize);
        probeFont.Dispose();
        return ctor;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var c in text)
            if (IsCjkChar(c)) return true;
        return false;
    }

    private static bool IsCjkChar(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF'
        or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    private static bool IsPrefix(char c) => PrefixParticles.Contains(c);

    private static bool IsSuffix(char c) => SuffixParticles.Contains(c);

    private static bool IsParticleText(string text)
    {
        if (text.Length == 0) return false;
        var any = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            any = true;
            if (!IsPrefix(c) && !IsSuffix(c)) return false;
        }

        return any;
    }

    private static Typeface ResolveTypeface(in FoliaFrame frame, bool cjkLine)
    {
        var candidates = cjkLine ? CjkSerifFamilies : LatinSerifFamilies;
        foreach (var family in candidates)
        {
            try
            {
                var match = SKFontManager.Default.MatchFamily(family);
                if (match is null) continue;
                var name = match.FamilyName ?? string.Empty;
                match.Dispose();
                var first = family.Split(' ')[0];
                if (name.Contains(first, StringComparison.OrdinalIgnoreCase) || name.Contains(family, StringComparison.OrdinalIgnoreCase))
                    return new Typeface(new FontFamily(family), FontStyle.Normal, FontWeight.Bold);
            }
            catch
            {
                // A missing family is not fatal: fall through to the document typeface.
            }
        }

        var weight = (int)frame.Typeface.Weight >= (int)FontWeight.SemiBold ? frame.Typeface.Weight : FontWeight.Bold;
        return new Typeface(frame.Typeface.FontFamily, frame.Typeface.Style, weight);
    }

    // ------------------------------------------------------------------ word units

    private static CadenzaUnit[] BuildUnits(FoliaLine line, bool cjkLine, int seed)
    {
        var glyphs = line.Glyphs;
        var words = new List<FoliaWord>();
        foreach (var word in line.Words)
            if (word.Width > 0 && word.GlyphCount > 0 && !string.IsNullOrWhiteSpace(word.Text))
                words.Add(word);

        var ranges = new List<(int First, int Last)>();
        if (words.Count >= 2)
        {
            foreach (var word in words)
            {
                var first = word.FirstGlyph;
                var last = Math.Min(glyphs.Count, word.FirstGlyph + word.GlyphCount);
                while (last > first + 1 && glyphs[last - 1].IsSpace) last--;
                if (last <= first) continue;
                var visible = new List<int>(last - first);
                for (var i = first; i < last; i++)
                    if (!glyphs[i].IsSpace) visible.Add(i);
                if (visible.Count == 0) continue;
                if (cjkLine && visible.Count > 4 && IsAllCjk(glyphs, visible))
                    AddChunkRanges(ranges, visible, ChunkCjk(glyphs, visible));
                else
                    ranges.Add((first, last));
            }
        }

        if (ranges.Count == 0)
        {
            var visible = new List<int>();
            for (var i = 0; i < glyphs.Count; i++)
                if (!glyphs[i].IsSpace) visible.Add(i);
            if (visible.Count > 0)
            {
                if (cjkLine && visible.Count > 3)
                    AddChunkRanges(ranges, visible, ChunkCjk(glyphs, visible));
                else
                    ranges.Add((visible[0], visible[^1] + 1));
            }
        }

        var result = new List<CadenzaUnit>(ranges.Count);
        var order = 0;
        foreach (var (first, last) in ranges)
        {
            var unit = MakeUnit(line, first, last, order, seed, cjkLine);
            result.Add(unit);
            order++;
        }

        return [.. result];
    }

    private static bool IsAllCjk(IReadOnlyList<FoliaGlyph> glyphs, List<int> visible)
    {
        foreach (var i in visible)
            if (!glyphs[i].IsCjk) return false;
        return true;
    }

    private static void AddChunkRanges(List<(int First, int Last)> ranges, List<int> visible, int[] lengths)
    {
        var cursor = 0;
        foreach (var length in lengths)
        {
            var take = Math.Min(length, visible.Count - cursor);
            if (take <= 0) break;
            ranges.Add((visible[cursor], visible[cursor + take - 1] + 1));
            cursor += take;
        }
    }

    private static CadenzaUnit MakeUnit(FoliaLine line, int first, int last, int order, int seed, bool cjkLine)
    {
        var glyphs = line.Glyphs;
        var text = line.TextOf(first, last);
        var graphemes = 0;
        var allCjk = true;
        for (var i = first; i < last; i++)
        {
            if (glyphs[i].IsSpace) continue;
            graphemes++;
            if (!glyphs[i].IsCjk) allCjk = false;
        }

        var startMs = double.MaxValue;
        var endMs = double.MinValue;
        var anyTiming = false;
        for (var i = first; i < last; i++)
        {
            var glyph = glyphs[i];
            if (glyph.IsSpace || glyph.Timing is not { } timing) continue;
            if (timing.StartTimeMs < startMs) startMs = timing.StartTimeMs;
            if (timing.EndTimeMs > endMs) endMs = timing.EndTimeMs;
            anyTiming = true;
        }

        if (!anyTiming)
        {
            var totalWidth = MathF.Max(1f, line.Width);
            startMs = line.StartMs + glyphs[first].X / totalWidth * line.DurationMs;
            endMs = line.StartMs + (glyphs[last - 1].X + glyphs[last - 1].Advance) / totalWidth * line.DurationMs;
            if (endMs <= startMs) endMs = startMs + 1;
        }

        var isParticle = cjkLine ? allCjk && IsParticleText(text) : StopWords.Contains(text.Trim());
        return new CadenzaUnit
        {
            Order = order,
            FirstGlyph = first,
            LastGlyph = last,
            Text = text,
            Graphemes = Math.Max(1, graphemes),
            IsCjk = cjkLine || allCjk,
            IsParticle = isParticle,
            StartMs = startMs,
            EndMs = endMs,
            BaseWidth = line.WidthOf(first, last),
            Phase = FoliaMath.Hash(seed + order * 131, 29) * FoliaMath.Tau + order * .71f
        };
    }

    /// <summary>
    /// Splits a run of CJK graphemes into 2-3 grapheme groups. A tiny dynamic program prefers breaks after
    /// structural particles (的/了/过...), before adverb/preposition particles (再/都/不...), and balanced lengths.
    /// </summary>
    private static int[] ChunkCjk(IReadOnlyList<FoliaGlyph> glyphs, List<int> visible)
    {
        var n = visible.Count;
        if (n <= 3) return [n];
        var chars = new char[n];
        for (var i = 0; i < n; i++)
        {
            var t = glyphs[visible[i]].Text;
            chars[i] = t.Length > 0 ? t[0] : '\0';
        }

        var k = n > 6 ? Math.Max(3, (int)MathF.Round(n / 2.85f)) : 3;
        k = Math.Clamp(k, 1, Math.Max(1, n / 2));
        var stride = n + 1;
        var dp = new float[(k + 1) * stride];
        var prev = new int[(k + 1) * stride];
        Array.Fill(dp, float.PositiveInfinity);
        Array.Fill(prev, -1);
        dp[0] = 0f;

        for (var s = 1; s <= k; s++)
        {
            for (var b = 1; b <= n; b++)
            {
                for (var len = 2; len <= 4; len++)
                {
                    var a = b - len;
                    if (a < 0) continue;
                    var before = dp[(s - 1) * stride + a];
                    if (!float.IsFinite(before)) continue;
                    var value = before + SegmentCost(chars, a, b, n, k) + (a > 0 ? CutCost(chars, a) : 0f);
                    if (value < dp[s * stride + b])
                    {
                        dp[s * stride + b] = value;
                        prev[s * stride + b] = a;
                    }
                }
            }
        }

        if (!float.IsFinite(dp[k * stride + n])) return SplitEvenly(n, k);
        var cuts = new int[k + 1];
        cuts[k] = n;
        var bound = n;
        for (var s = k; s >= 1; s--)
        {
            bound = prev[s * stride + bound];
            if (bound < 0) return SplitEvenly(n, k);
            cuts[s - 1] = bound;
        }

        var lengths = new int[k];
        for (var i = 0; i < k; i++) lengths[i] = cuts[i + 1] - cuts[i];
        return lengths;
    }

    private static int[] SplitEvenly(int n, int k)
    {
        var lengths = new int[k];
        var cursor = 0;
        for (var i = 0; i < k; i++)
        {
            var take = i == k - 1 ? n - cursor : Math.Max(1, (int)MathF.Round((i + 1) * (float)n / k) - cursor);
            lengths[i] = Math.Max(1, take);
            cursor += lengths[i];
        }

        return lengths;
    }

    private static float CutCost(char[] g, int c)
    {
        var left = g[c - 1];
        var right = g[c];
        if (IsSuffix(left)) return -3f;
        if (IsSuffix(right)) return 3f;
        if (IsPrefix(left) && IsPrefix(right)) return 4f;
        if (IsPrefix(right)) return -3f;
        if (IsPrefix(left)) return c >= 2 && IsPrefix(g[c - 2]) ? .3f : 1.5f;
        return .8f;
    }

    private static float SegmentCost(char[] g, int a, int b, int n, int k)
    {
        var len = b - a;
        var d = len - n / (float)k;
        var cost = d * d * .35f;
        cost += len == 3 ? .6f : len == 2 ? .4f : len == 4 ? 2.4f : 4f;
        if (IsSuffix(g[b - 1])) cost += len == 3 ? -1.2f : .9f;
        if (IsPrefix(g[b - 1])) cost += .6f;
        if (IsPrefix(g[a])) cost -= .4f;
        if (IsSuffix(g[a])) cost += 3f;
        return cost;
    }

    // ------------------------------------------------------------------ emphasis & rows

    private static void AssignEmphasis(CadenzaUnit[] units, bool cjkLine, int seed)
    {
        var n = units.Length;
        if (n == 0) return;
        var center = (n - 1) * .5f;
        var hero = 0;
        if (cjkLine)
        {
            var bestDistance = float.MaxValue;
            var found = false;
            for (var i = 0; i < n; i++)
            {
                if (units[i].IsParticle) continue;
                var distance = MathF.Abs(i - center);
                if (distance < bestDistance - .0001f)
                {
                    bestDistance = distance;
                    hero = i;
                    found = true;
                }
            }

            if (!found)
            {
                for (var i = 0; i < n; i++)
                {
                    var distance = MathF.Abs(i - center);
                    if (distance < bestDistance - .0001f)
                    {
                        bestDistance = distance;
                        hero = i;
                    }
                }
            }
        }
        else
        {
            var bestScore = float.MinValue;
            for (var i = 0; i < n; i++)
            {
                var sem = MathF.Min(units[i].Graphemes * .08f, .36f);
                var bias = 1f - MathF.Abs(i - center) / n;
                var score = sem + bias * .18f;
                if (score > bestScore + .0001f)
                {
                    bestScore = score;
                    hero = i;
                }
            }
        }

        var smallIndex = -1;
        if (n == 3)
        {
            var firstOther = hero == 0 ? 1 : 0;
            var secondOther = hero == 2 ? 1 : 2;
            smallIndex = FoliaMath.Hash(seed, 23) > .5f ? secondOther : firstOther;
        }

        for (var i = 0; i < n; i++)
        {
            var unit = units[i];
            var g = unit.Graphemes;
            var h = FoliaMath.Hash(seed + i * 73, 19);
            float scale;
            if (i == hero)
            {
                unit.IsHero = true;
                if (!cjkLine) scale = g <= 4 ? 1.52f : g <= 7 ? 1.40f : 1.28f;
                else scale = g == 1 ? 1.52f : g == 2 ? 1.42f : 1.24f;
            }
            else if (cjkLine && unit.IsParticle)
            {
                scale = .68f + .10f * h;
            }
            else if (!cjkLine && unit.IsParticle)
            {
                scale = .68f + .10f * h;
            }
            else if (cjkLine)
            {
                if (n == 3)
                    scale = i == smallIndex ? .71f + .11f * h : .98f + .12f * h;
                else if (g == 1) scale = .80f + .38f * h;
                else if (g == 2) scale = .82f + .30f * h;
                else scale = .82f + .24f * h;
            }
            else
            {
                if (g <= 4) scale = .85f + .25f * h;
                else if (g <= 7) scale = .92f + .22f * h;
                else scale = .84f + .20f * h;
            }

            unit.Scale = Math.Clamp(scale, .65f, 1.55f);
            var tilt = (i + seed) % 2 == 0 ? 1f : -1f;
            var magnitude = 4f + 13f * FoliaMath.Hash(seed + i * 131, 3);
            if (unit.IsHero) magnitude = 2f + 6f * FoliaMath.Hash(seed + i * 131, 3);
            unit.Rotate = tilt * magnitude;
            unit.WaitRotSign = -tilt;
            unit.PassedRotate = FoliaMath.Signed(seed + i * 131, 11) * (4f + 5f * FoliaMath.Hash(seed + i * 131, 13));
        }
    }

    private static CadenzaUnit[][] SplitRows(CadenzaUnit[] units, int bands, out CadenzaUnit[] widest)
    {
        var n = units.Length;
        if (n == 0)
        {
            widest = [];
            return [];
        }

        if (bands <= 1 || n == 1)
        {
            widest = [.. units];
            return [widest];
        }

        var pref = new float[n + 1];
        for (var i = 0; i < n; i++) pref[i + 1] = pref[i] + units[i].BaseWidth * units[i].Scale;
        var total = pref[n];
        bands = Math.Min(bands, n);
        var cuts = new int[bands + 1];
        cuts[bands] = n;
        float best = float.MaxValue;
        if (bands == 2)
        {
            var cut = 1;
            for (var i = 1; i < n; i++)
            {
                var score = MathF.Max(pref[i], total - pref[i]);
                if (score < best - .001f)
                {
                    best = score;
                    cut = i;
                }
            }

            cuts[1] = cut;
        }
        else
        {
            var bestI = 1;
            var bestJ = 2;
            for (var i = 1; i < n - 1; i++)
            for (var j = i + 1; j < n; j++)
            {
                var score = MathF.Max(pref[i], MathF.Max(pref[j] - pref[i], total - pref[j]));
                if (score < best - .001f)
                {
                    best = score;
                    bestI = i;
                    bestJ = j;
                }
            }

            cuts[1] = bestI;
            cuts[2] = bestJ;
        }

        var rows = new CadenzaUnit[bands][];
        var cursor = 0;
        widest = [];
        var widestWidth = -1f;
        for (var r = 0; r < bands; r++)
        {
            var end = cuts[r + 1];
            rows[r] = units[cursor..end];
            var width = pref[end] - pref[cursor];
            if (width > widestWidth)
            {
                widestWidth = width;
                widest = rows[r];
            }

            cursor = end;
        }

        return rows;
    }

    private static float RowRequired(CadenzaUnit[] row, float size, float initialSize, float gapMul)
    {
        var k = size / initialSize;
        var sum = 0f;
        foreach (var u in row)
        {
            var w = u.BaseWidth * k * u.Scale;
            var h = size * u.Scale * (u.IsCjk ? .98f : .92f);
            var angle = u.Rotate * MathF.PI / 180f;
            var cos = MathF.Abs(MathF.Cos(angle));
            var sin = MathF.Abs(MathF.Sin(angle));
            // Match the collision boxes used by Place: the full rotated footprint, not a shrunken guess.
            var cw = w * 1.02f;
            var ch = h * 1.02f;
            sum += cw * cos + ch * sin;
        }

        return sum + MathF.Max(0, row.Length - 1) * size * gapMul;
    }

    // ------------------------------------------------------------------ placement

    private void Place(CadenzaUnit[] units, CadenzaUnit[][] rows, float size, float gapMul, float focusY, float top,
        float bottom, float innerL, float innerR, int seed)
    {
        var innerW = innerR - innerL;
        var fieldL = W * .085f;
        var fieldR = W * .915f;
        var bands = rows.Length;
        if (bands == 0 || units.Length == 0) return;

        float[] bandCenters = bands switch
        {
            1 => [focusY],
            2 => [focusY - H * .175f, focusY + H * .175f],
            _ => [focusY - H * .225f, focusY, focusY + H * .225f]
        };
        var jitter = H * (bands == 1 ? .265f : bands == 2 ? .055f : .04f);
        var occupied = new List<(float X, float Y, float W, float H)>(units.Length);
        var uid = 0;

        for (var r = 0; r < bands; r++)
        {
            var row = rows[r];
            var m = row.Length;
            if (m == 0) continue;
            var dense = units.Length > 9;
            var gap = size * gapMul;
            var aw = new float[m];
            var ah = new float[m];
            var caw = new float[m];
            var cah = new float[m];
            var sumCaw = 0f;
            for (var j = 0; j < m; j++)
            {
                var u = row[j];
                var angle = u.Rotate * MathF.PI / 180f;
                var cos = MathF.Abs(MathF.Cos(angle));
                var sin = MathF.Abs(MathF.Sin(angle));
                aw[j] = u.Width * cos + u.Height * sin;
                ah[j] = u.Width * sin + u.Height * cos;
                caw[j] = aw[j];
                cah[j] = ah[j];
                sumCaw += caw[j];
            }

            var leftover = MathF.Max(0f, innerW - (sumCaw + gap * (m - 1)));
            var weights = new float[m + 1];
            var totalWeight = 0f;
            for (var j = 0; j <= m; j++)
            {
                var h = FoliaMath.Hash(seed + r * 31 + j, 41);
                weights[j] = dense ? 1f : j == 0 || j == m ? .10f + .25f * h : .55f + 1.25f * h;
                totalWeight += weights[j];
            }

            var cursor = innerL + leftover * weights[0] / totalWeight;

            // Vertical scatter: non-hero units are ranked deterministically and spread across the band so
            // every single-band line spans roughly 58-66% of the stage height.
            var order = new int[m];
            for (var j = 0; j < m; j++) order[j] = j;
            Array.Sort(order, (a, b) =>
            {
                var cmp = FoliaMath.Hash(seed + (uid + a) * 131, 17).CompareTo(FoliaMath.Hash(seed + (uid + b) * 131, 17));
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
            var vertical = new float[m];
            var nonHero = 0;
            for (var j = 0; j < m; j++)
                if (!row[j].IsHero) nonHero++;
            var rank = 0;
            for (var oi = 0; oi < m; oi++)
            {
                var j = order[oi];
                if (row[j].IsHero) continue;
                vertical[j] = nonHero > 1 ? -1f + 2f * rank / (nonHero - 1) : 0f;
                rank++;
            }

            var denseLatin = dense && !row[0].IsCjk;
            for (var j = 0; j < m; j++)
            {
                var u = row[j];
                if (u.IsHero) vertical[j] = .22f * FoliaMath.Signed(seed + (uid + j) * 131, 17);
                vertical[j] += .09f * FoliaMath.Signed(seed + (uid + j) * 53, 23);
                if (denseLatin) vertical[j] = 0f;
                var cy = Math.Clamp(bandCenters[r] + vertical[j] * jitter, top + ah[j] * .5f + 6f, bottom - ah[j] * .5f - 6f);
                var jitterX = dense ? 0f : FoliaMath.Signed(seed + uid * 53, 29) * size * .12f;
                var cx = Math.Clamp(cursor + caw[j] * .5f + jitterX, fieldL + aw[j] * .5f + 4f, fieldR - aw[j] * .5f - 4f);
                var pad = size * .10f;
                var placed = false;
                for (var shrink = 0; shrink < 8 && !placed; shrink++)
                {
                    for (var attempt = 0; attempt < 55 && !placed; attempt++)
                    {
                        var dx = PlacementDx[attempt % PlacementDx.Length] * size;
                        var dy = PlacementDy[attempt / PlacementDx.Length] * size;

                        var tx = Math.Clamp(cx + dx, fieldL + aw[j] * .5f + 4f, fieldR - aw[j] * .5f - 4f);
                        var ty = Math.Clamp(cy + dy, top + ah[j] * .5f + 6f, bottom - ah[j] * .5f - 6f);
                        if (Collides(occupied, tx, ty, caw[j], cah[j], pad)) continue;
                        cx = tx;
                        cy = ty;
                        placed = true;
                    }

                    if (placed) break;
                    u.Scale *= .92f;
                    u.Width *= .92f;
                    u.Height *= .92f;
                    aw[j] *= .92f;
                    ah[j] *= .92f;
                    caw[j] *= .92f;
                    cah[j] *= .92f;
                }

                u.CenterX = cx;
                u.CenterY = cy;
                occupied.Add((cx, cy, caw[j], cah[j]));
                cursor += caw[j] + gap + leftover * weights[j + 1] / totalWeight;
                uid++;
            }
        }

        // Motion seeds that depend on the final size and position.
        for (var i = 0; i < units.Length; i++)
        {
            var u = units[i];
            var h = FoliaMath.Hash(seed + i * 131, 7);
            var h2 = FoliaMath.Hash(seed + i * 131, 17);
            var ox = u.CenterX - W * .5f;
            var oy = u.CenterY - H * .46f;
            var len = MathF.Max(1f, MathF.Sqrt(ox * ox + oy * oy));
            var ux = ox / len;
            var uy = oy / len;
            var drift = size * (.065f + .075f * h);
            u.DriftX = ux * drift + FoliaMath.Signed(seed + i * 131, 23) * size * .025f;
            u.DriftY = uy * drift * .8f + FoliaMath.Signed(seed + i * 131, 31) * size * .025f;
            u.EnterRot = u.WaitRotSign * (9f + 8f * h);
            u.EnterDx = -(ox >= 0 ? 1f : -1f) * size * (.13f + .10f * h2);
            u.EnterDy = size * (.22f + .16f * h);
            u.ExitX = ux * size * (.14f + .10f * h) + FoliaMath.Signed(seed + i * 131, 37) * size * .04f;
            u.ExitY = uy * size * (.12f + .08f * h) - size * (.08f + .06f * h2);
            u.ExitRotate = u.WaitRotSign * (5f + 4f * h);

            // The halo ring travels between units; keep its circle on stage and clear of the caption block.
            var desiredR = MathF.Max(u.Width * .52f, u.Height * .82f) + size * .08f;
            var ringX = u.CenterX;
            var ringY = u.CenterY - size * .02f;
            var maxR = MathF.Min(MathF.Min(ringX - W * .03f, W * .97f - ringX),
                MathF.Min(ringY - H * .045f, H * .885f - ringY));
            u.RingX = ringX;
            u.RingY = ringY;
            u.RingR = MathF.Max(size * .36f, MathF.Min(desiredR, maxR));
        }
    }

    private static bool Collides(List<(float X, float Y, float W, float H)> occupied, float x, float y, float w, float h, float pad)
    {
        foreach (var other in occupied)
        {
            if (MathF.Abs(x - other.X) < (w + other.W) * .5f + pad * 2f &&
                MathF.Abs(y - other.Y) < (h + other.H) * .5f + pad * 2f)
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ echoes & hit area

    private static CadenzaEcho[] BuildEchoes(CadenzaUnit[] units, CadenzaLayout layout, in FoliaFrame frame, float size, int seed)
    {
        if (units.Length == 0) return [];
        var w = frame.W;
        var h = frame.H;
        var light = frame.Light;
        CadenzaUnit hero = units[0];
        foreach (var u in units)
            if (u.IsHero)
            {
                hero = u;
                break;
            }

        CadenzaUnit second = hero;
        var bestWidth = -1f;
        foreach (var u in units)
        {
            if (ReferenceEquals(u, hero) || u.IsParticle) continue;
            if (u.BaseWidth > bestWidth)
            {
                bestWidth = u.BaseWidth;
                second = u;
            }
        }

        if (ReferenceEquals(second, hero))
        {
            foreach (var u in units)
            {
                if (ReferenceEquals(u, hero)) continue;
                second = u;
                break;
            }
        }

        CadenzaUnit third = hero;
        foreach (var u in units)
        {
            if (ReferenceEquals(u, hero) || ReferenceEquals(u, second)) continue;
            third = u;
            break;
        }

        if (ReferenceEquals(third, hero) && !ReferenceEquals(second, hero)) third = second;

        float UnitHeight(CadenzaUnit u) => size * (u.IsCjk ? .98f : .92f);
        var echoes = new List<CadenzaEcho>(3);
        var phaseA = FoliaMath.Hash(seed + 3, 51) * FoliaMath.Tau;
        AddEcho(hero, targetH: h * .50f, maxW: w * .42f, cx: w * .79f, cy: h * .36f,
            rot: 12f + 6f * FoliaMath.Hash(seed + 5, 61), tint: 0,
            fill: light ? .055f : .042f, stroke: light ? .098f : .086f, phase: phaseA, driftX: w * .011f, driftY: h * .014f);

        if (!ReferenceEquals(second, hero))
        {
            var phaseB = FoliaMath.Hash(seed + 7, 53) * FoliaMath.Tau;
            AddEcho(second, targetH: h * .35f, maxW: w * .28f, cx: w * .185f, cy: h * .67f,
                rot: -(12f + 6f * FoliaMath.Hash(seed + 9, 67)), tint: 2,
                fill: light ? .052f : .038f, stroke: 0f, phase: phaseB, driftX: w * .013f, driftY: h * .016f);
        }

        if (!ReferenceEquals(third, hero))
        {
            var phaseC = FoliaMath.Hash(seed + 11, 57) * FoliaMath.Tau;
            AddEcho(third, targetH: h * .25f, maxW: w * .22f, cx: w * .235f, cy: h * .225f,
                rot: -(19f + 7f * FoliaMath.Hash(seed + 13, 71)), tint: 1,
                fill: 0f, stroke: light ? .078f : .062f, phase: phaseC, driftX: w * .009f, driftY: h * .012f);
        }

        return [.. echoes];

        void AddEcho(CadenzaUnit unit, float targetH, float maxW, float cx, float cy, float rot, int tint, float fill,
            float stroke, float phase, float driftX, float driftY)
        {
            var unitH = MathF.Max(1f, UnitHeight(unit));
            var scale = targetH / unitH;
            scale = MathF.Min(scale, maxW / MathF.Max(1f, unit.BaseWidth));
            var ew = unit.BaseWidth * scale;
            var eh = unitH * scale;
            var angle = rot * MathF.PI / 180f;
            var bw = ew * MathF.Abs(MathF.Cos(angle)) + eh * MathF.Abs(MathF.Sin(angle));
            var bh = ew * MathF.Abs(MathF.Sin(angle)) + eh * MathF.Abs(MathF.Cos(angle));
            var x = Math.Clamp(cx, w * .02f + bw * .5f, w * .98f - bw * .5f);
            var y = Math.Clamp(cy, h * .055f + bh * .5f, h * .80f - bh * .5f);
            echoes.Add(new CadenzaEcho(unit.Order, x, y, rot, scale, phase, fill, stroke, tint, driftX, driftY));
        }
    }

    private static Rect BuildHit(CadenzaUnit[] units, float w, float h, float size)
    {
        if (units.Length == 0) return new Rect(w * .12f, h * .24f, w * .76f, h * .48f);
        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;
        foreach (var u in units)
        {
            var angle = u.Rotate * MathF.PI / 180f;
            var cos = MathF.Abs(MathF.Cos(angle));
            var sin = MathF.Abs(MathF.Sin(angle));
            var aw = u.Width * cos + u.Height * sin;
            var ah = u.Width * sin + u.Height * cos;
            minX = MathF.Min(minX, u.CenterX - aw * .5f);
            maxX = MathF.Max(maxX, u.CenterX + aw * .5f);
            minY = MathF.Min(minY, u.CenterY - ah * .5f);
            maxY = MathF.Max(maxY, u.CenterY + ah * .5f);
        }

        var pad = size * .2f;
        var left = Math.Clamp(minX - pad, 0f, w);
        var top = Math.Clamp(minY - pad, 0f, h);
        var right = Math.Clamp(maxX + pad, 0f, w);
        var bottom = Math.Clamp(maxY + pad, 0f, h);
        return new Rect(left, top, MathF.Max(1f, right - left), MathF.Max(1f, bottom - top));
    }

    public void Dispose()
    {
        Font.Dispose();
    }
}
