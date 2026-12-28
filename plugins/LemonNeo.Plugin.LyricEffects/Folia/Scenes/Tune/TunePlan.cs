using System.Globalization;
using System.Text;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>One pixel-font glyph of a lyric banner with its karaoke timing and word index.</summary>
internal sealed class TuneLetter
{
    public required TuneGlyph Glyph { get; init; }
    public required int CodePoint { get; init; }
    public required bool Space { get; init; }
    public required int Offset { get; init; }
    public required int Width { get; init; }
    public required double StartMs { get; init; }
    public required double EndMs { get; init; }
    public required int Word { get; init; }
}

/// <summary>A single drifting banner: one wrapped part of one lyric line, with its lane and lane-planning state.</summary>
internal sealed class TuneBanner
{
    public required int LineIndex { get; init; }
    public required int PartIndex { get; init; }
    public required TuneLetter[] Letters { get; init; }
    public required int Width { get; init; }
    public required double StartMs { get; init; }
    public required double EndMs { get; init; }
    public double Spawn { get; set; }
    public int Y { get; set; }
    public int Lane { get; set; }
    public double ExitLeft { get; set; }
}

/// <summary>One visible banner on screen at a moment: where it sits, how much is already sung and how bright it is.</summary>
internal struct TuneLayoutItem
{
    public TuneBanner Banner;
    public float Left;
    public int Lit;
    public float Alpha;
    public bool Current;
}

/// <summary>
/// Pixel lyrics: wraps each line at spaces or between CJK characters, plans lanes at one shared speed so banners
/// never overlap, and computes where every banner sits at a given playback second. Pure time functions keep seeking
/// exact; the plan is immutable once built.
/// </summary>
internal sealed class TunePlan
{
    private const double Gap = 4;
    private const double CatchUp = .6;
    private const double Glide = .75;
    private const float Marginfactor = .04f;

    private readonly List<TuneBanner>[] _byLine;

    public required int Cols { get; init; }
    public required int Rows { get; init; }
    public required int Height { get; init; }
    public required int Lanes { get; init; }
    public required int TopRow { get; init; }
    public required int Pitch { get; init; }
    public required int Margin { get; init; }
    public required double Speed { get; init; }
    public required IReadOnlyList<TuneBanner> Items { get; init; }
    public required int LineCount { get; init; }

    private TunePlan(List<TuneBanner>[] byLine) => _byLine = byLine;

    public static TunePlan Build(IReadOnlyList<LyricsLine> lines, int cols, int rows, TunePixelFont font)
    {
        var height = font.Height;
        var margin = Math.Max(2, (int)MathF.Round(cols * Marginfactor));
        var maxWidth = Math.Max(8, cols - 2 * margin);
        var banners = new List<TuneBanner>();
        var byLine = new List<TuneBanner>[lines.Count];
        for (var i = 0; i < lines.Count; i++) byLine[i] = new List<TuneBanner>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var text = line.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text)) continue;
            var (start, end) = Bounds(lines, index);
            var letters = PrepareLetters(text, line.Words, start, end, font);
            if (letters.Count == 0) continue;
            var parts = Wrap(letters, maxWidth, start, end);
            for (var p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                if (part.Letters.Length == 0) continue;
                var banner = new TuneBanner
                {
                    LineIndex = index,
                    PartIndex = p,
                    Letters = part.Letters,
                    Width = part.Width,
                    StartMs = part.StartMs,
                    EndMs = part.EndMs
                };
                banners.Add(banner);
                byLine[index].Add(banner);
            }
        }

        var first = Math.Max((int)MathF.Ceiling(rows * .06f), 0);
        var band = Math.Max(0, (int)MathF.Floor(rows * .35f) - first);
        var lanes = Math.Max(1, Math.Min(3, (band + 2) / (height + 2)));
        var pitch = Math.Max(height + 1, band / lanes);
        var total = 0d;
        foreach (var b in banners) total += b.Width + 8;
        var span = banners.Count > 0 ? Math.Max(1d, banners[^1].StartMs - banners[0].StartMs + 8) : 8d;
        var speed = Math.Min(cols * 3d / 13, Math.Max(cols / 13d, total * 1.15 / span / lanes));
        var available = new double[lanes];
        Array.Fill(available, double.NegativeInfinity);
        foreach (var item in banners)
        {
            var lead = Math.Max(.3 * cols, Math.Min(item.Width + margin, cols));
            var desired = item.StartMs - lead / speed;
            var lane = 0;
            for (var l = 1; l < lanes; l++)
                if (available[l] < available[lane]) lane = l;
            var spawn = Math.Max(desired, available[lane]);
            item.Spawn = spawn;
            item.Lane = lane;
            item.Y = first + lane * pitch + Math.Max(0, (pitch - height) / 2);
            var after = spawn + (item.Width + 8) / speed;
            available[lane] = Math.Min(after, Math.Max(after - LateOf(item, cols, speed) / speed, item.StartMs));
            item.ExitLeft = SungLeft(item, item.EndMs, cols, speed);
        }

        return new TunePlan(byLine)
        {
            Cols = cols,
            Rows = rows,
            Height = height,
            Lanes = lanes,
            TopRow = first,
            Pitch = pitch,
            Margin = margin,
            Speed = speed,
            Items = banners,
            LineCount = lines.Count
        };
    }

    public IReadOnlyList<TuneBanner> PartsOf(int lineIndex) =>
        lineIndex >= 0 && lineIndex < _byLine.Length ? _byLine[lineIndex] : [];

    /// <summary>Seconds since the active grapheme of <paramref name="lineIndex"/> started, or -1 when none is sounding.</summary>
    public double ActiveLetterAge(int lineIndex, double now)
    {
        var parts = PartsOf(lineIndex);
        var best = -1d;
        foreach (var banner in parts)
        {
            foreach (var letter in banner.Letters)
            {
                if (letter.Space) continue;
                if (letter.StartMs <= now && now < letter.EndMs)
                {
                    var age = now - letter.StartMs;
                    if (best < 0 || age < best) best = age;
                }
            }
        }

        return best;
    }

    /// <summary>The banner of the active line being sung right now (the latest part whose singing has started).</summary>
    public TuneBanner? CurrentBanner(int lineIndex, double now)
    {
        var parts = PartsOf(lineIndex);
        TuneBanner? current = null;
        foreach (var part in parts)
            if (part.StartMs <= now) current = part;
        return current ?? (parts.Count > 0 ? parts[0] : null);
    }

    public static (double Start, double End) Bounds(IReadOnlyList<LyricsLine> lines, int index)
    {
        var line = lines[index];
        double? next = index + 1 < lines.Count ? lines[index + 1].EffectiveStartTimeMs : null;
        var startMs = line.EffectiveStartTimeMs ?? next ?? 0;
        var endMs = line.EffectiveEndTimeMs ?? next ?? startMs + Math.Max(2400, (line.Text?.Length ?? 0) * 210d);
        if (endMs <= startMs) endMs = startMs + Math.Max(1800, (line.Text?.Length ?? 0) * 180d);
        return (startMs / 1000d, endMs / 1000d);
    }

    private readonly record struct RawLetter(string Text, int CodePoint, int SourceStart, int Width, double Start, double End, int Word);

    private static List<TuneLetter> PrepareLetters(string text, IReadOnlyList<LyricsWord>? words, double start, double end,
        TunePixelFont font)
    {
        var raws = new List<RawLetter>(text.Length);
        var totalWidth = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var sourceStart = elements.ElementIndex;
            var normalized = element.Normalize(NormalizationForm.FormC);
            var space = string.IsNullOrWhiteSpace(normalized);
            if (space)
            {
                var blank = font.Get(' ');
                var width = Math.Max(3, blank.Width);
                raws.Add(new RawLetter(" ", ' ', sourceStart, width, -1, -1, -1));
                totalWidth += width;
                continue;
            }

            foreach (var rune in normalized.EnumerateRunes())
            {
                var glyph = font.Get(rune.Value);
                var width = Math.Max(1, glyph.Width);
                raws.Add(new RawLetter(rune.ToString(), rune.Value, sourceStart, width, -1, -1, -1));
                totalWidth += width;
            }
        }

        if (raws.Count == 0 || totalWidth <= 0) return [];

        var duration = Math.Max(.05, end - start);
        // Baseline: spread each line evenly over its width, weighted by glyph advance.
        var cumulative = 0;
        for (var i = 0; i < raws.Count; i++)
        {
            var before = cumulative;
            cumulative += raws[i].Width;
            raws[i] = raws[i] with
            {
                Start = start + duration * before / totalWidth,
                End = start + duration * cumulative / totalWidth
            };
        }

        // Provider word timings win: a word's time is shared across its graphemes by advance.
        if (words is { Count: > 0 })
        {
            var searchFrom = 0;
            for (var w = 0; w < words.Count; w++)
            {
                var word = words[w];
                if (string.IsNullOrEmpty(word.Text)) continue;
                var found = text.IndexOf(word.Text, Math.Min(searchFrom, text.Length), StringComparison.Ordinal);
                if (found < 0) found = text.IndexOf(word.Text, StringComparison.Ordinal);
                if (found < 0) continue;
                searchFrom = found + word.Text.Length;
                var first = -1;
                var last = -1;
                var widthSum = 0;
                for (var i = 0; i < raws.Count; i++)
                {
                    if (raws[i].SourceStart < found || raws[i].SourceStart >= found + word.Text.Length) continue;
                    if (first < 0) first = i;
                    last = i + 1;
                    widthSum += raws[i].Width;
                }

                if (first < 0 || widthSum <= 0) continue;
                var wStart = word.StartTimeMs / 1000d;
                var wEnd = Math.Max(word.EndTimeMs / 1000d, wStart + .02);
                var wDuration = wEnd - wStart;
                var run = 0;
                for (var i = first; i < last; i++)
                {
                    var before = run;
                    run += raws[i].Width;
                    raws[i] = raws[i] with
                    {
                        Start = wStart + wDuration * before / widthSum,
                        End = wStart + wDuration * run / widthSum,
                        Word = w
                    };
                }
            }
        }

        // Keep timings inside the line and monotonic so the karaoke never runs backwards.
        var letters = new List<TuneLetter>(raws.Count);
        var offset = 0;
        var floor = start;
        for (var i = 0; i < raws.Count; i++)
        {
            var raw = raws[i];
            var s = Math.Clamp(raw.Start, start, end);
            if (s < floor) s = floor;
            var e = Math.Clamp(raw.End, s, end);
            floor = s;
            var glyph = raw.CodePoint == ' ' ? font.Get(' ') : font.Get(raw.CodePoint);
            letters.Add(new TuneLetter
            {
                Glyph = glyph,
                CodePoint = raw.CodePoint,
                Space = raw.CodePoint == ' ',
                Offset = offset,
                Width = raw.Width,
                StartMs = s,
                EndMs = Math.Max(e, s + .001),
                Word = raw.Word
            });
            offset += raw.Width;
        }

        return letters;
    }

    private static bool Closing(int c) =>
        c is '，' or '。' or '、' or '！' or '？' or '：' or '；' or ',' or '.' or '!' or '?' or ':' or ';' or ')' or ']' or '}' or
            '）' or '】' or '」' or '』' or '》' or '〉' or '…' or '~' or '〜' or 'ー' or 'っ' or 'ッ';

    private static bool Opening(int c) => c is '(' or '[' or '{' or '（' or '【' or '「' or '『' or '《' or '〈';

    private static bool Wide(int c) => c >= 0x2E80;

    private static bool Breakable(IReadOnlyList<TuneLetter> letters, int i)
    {
        var before = letters[i - 1];
        var after = letters[i];
        if (after.Space || Closing(after.CodePoint) || Opening(before.CodePoint)) return false;
        return before.Space || Wide(before.CodePoint) || Wide(after.CodePoint);
    }

    private readonly record struct Part(TuneLetter[] Letters, int Width, double StartMs, double EndMs);

    private static List<Part> Wrap(List<TuneLetter> letters, int maxWidth, double lineStart, double lineEnd)
    {
        var total = letters[^1].Offset + letters[^1].Width;
        if (total <= maxWidth || letters.Count < 2)
            return [new Part(letters.ToArray(), total, lineStart, lineEnd)];

        var cuts = new List<int>();
        var from = 0;
        while (from < letters.Count - 1 && total - letters[from].Offset > maxWidth)
        {
            var rest = total - letters[from].Offset;
            var ideal = letters[from].Offset + rest / MathF.Ceiling((float)rest / maxWidth);
            var best = -1;
            for (var i = from + 1; i < letters.Count; i++)
            {
                var offset = letters[i].Offset;
                if (offset - letters[from].Offset > maxWidth) break;
                if (Breakable(letters, i) && (best < 0 || MathF.Abs(offset - ideal) < MathF.Abs(letters[best].Offset - ideal))) best = i;
            }

            if (best < 0)
            {
                best = from + 1;
                while (best + 1 < letters.Count && letters[best + 1].Offset - letters[from].Offset <= maxWidth) best++;
            }

            cuts.Add(best);
            from = best;
        }

        var result = new List<Part>();
        var startIndex = 0;
        for (var k = 0; k <= cuts.Count; k++)
        {
            var endIndex = k < cuts.Count ? cuts[k] : letters.Count;
            var a = startIndex;
            var b = endIndex;
            while (a < b && letters[a].Space) a++;
            while (b > a && letters[b - 1].Space) b--;
            startIndex = endIndex;
            if (a >= b) continue;
            var left = letters[a].Offset;
            var slice = new TuneLetter[b - a];
            for (var i = a; i < b; i++)
            {
                var letter = letters[i];
                slice[i - a] = new TuneLetter
                {
                    Glyph = letter.Glyph,
                    CodePoint = letter.CodePoint,
                    Space = letter.Space,
                    Offset = letter.Offset - left,
                    Width = letter.Width,
                    StartMs = letter.StartMs,
                    EndMs = letter.EndMs,
                    Word = letter.Word
                };
            }

            var width = slice[^1].Offset + slice[^1].Width;
            var partStart = k > 0 ? slice[0].StartMs : lineStart;
            var partEnd = endIndex < letters.Count ? letters[endIndex].StartMs : lineEnd;
            result.Add(new Part(slice, width, Math.Min(partStart, partEnd), partEnd));
        }

        return result.Count > 0 ? result : [new Part(letters.ToArray(), total, lineStart, lineEnd)];
    }

    private static double LateOf(TuneBanner item, int cols, double speed)
    {
        var margin = Math.Max(2, (int)MathF.Round(cols * Marginfactor));
        return Math.Max(0, cols - (item.StartMs - item.Spawn) * speed - Math.Max(margin, cols - item.Width - margin));
    }

    private static double CaughtUp(TuneBanner item, double now, int cols, double speed)
    {
        var late = LateOf(item, cols, speed);
        if (late <= 0.001) return 0;
        var glide = Math.Max(CatchUp, late / cols * Glide);
        var k = Math.Clamp((now - item.StartMs + glide) / glide, 0, 1);
        return late * k * k * (3 - 2 * k);
    }

    private static double LeftOf(TuneBanner item, double now, int cols, double speed)
    {
        if (now < item.StartMs) return cols - (now - item.Spawn) * speed - CaughtUp(item, now, cols, speed);
        if (now < item.EndMs) return SungLeft(item, now, cols, speed);
        return item.ExitLeft - (now - item.EndMs) * speed;
    }

    private static double SungLeft(TuneBanner item, double now, int cols, double speed)
    {
        var drift = cols - (now - item.Spawn) * speed - CaughtUp(item, now, cols, speed);
        var duration = Math.Max(.001, item.EndMs - item.StartMs);
        var progress = Math.Clamp((now - item.StartMs) / (duration * .9), 0, 1);
        var target = item.Width > cols * .3 ? cols * .7 - (item.Width - cols * .3) * progress : double.PositiveInfinity;
        var count = SungCount(item, now);
        var letter = item.Letters[count > 0 ? count - 1 : 0];
        var right = cols - letter.Offset - letter.Width;
        return Math.Max(-letter.Offset, Math.Min(drift, Math.Min(target, right)));
    }

    public static int SungCount(TuneBanner item, double now)
    {
        var count = 0;
        var letters = item.Letters;
        while (count < letters.Length && letters[count].StartMs <= now) count++;
        return count;
    }

    /// <summary>Lay out the banners visible at <paramref name="now"/>; the active banner is appended last so it draws on top.</summary>
    public void Layout(double now, int activeLine, List<TuneLayoutItem> result)
    {
        result.Clear();
        var items = Items;
        var count = items.Count;
        if (count == 0) return;
        var cols = Cols;
        var lefts = new float[count];
        var lanes = new int[Lanes][];
        var laneCount = new int[Lanes];
        for (var l = 0; l < Lanes; l++) lanes[l] = new int[count];
        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            var left = (float)LeftOf(item, now, cols, Speed);
            lefts[i] = left;
            if (left > 2 * cols || left + item.Width < -cols) continue;
            var lane = Math.Clamp(item.Lane, 0, Lanes - 1);
            lanes[lane][laneCount[lane]++] = i;
        }

        for (var l = 0; l < Lanes; l++)
        {
            var list = lanes[l];
            var n = laneCount[l];
            for (var i = n - 2; i >= 0; i--)
            {
                var later = list[i + 1];
                if (lefts[later] >= cols) continue;
                var earlier = list[i];
                var limit = lefts[later] - items[earlier].Width - (float)Gap;
                if (lefts[earlier] > limit) lefts[earlier] = limit;
            }
        }

        TuneLayoutItem? current = null;
        for (var l = 0; l < Lanes; l++)
        {
            for (var k = 0; k < laneCount[l]; k++)
            {
                var i = lanes[l][k];
                var item = items[i];
                var left = lefts[i];
                if (left >= cols || left + item.Width < 0) continue;
                var sung = item.LineIndex == activeLine;
                var lit = sung && item.StartMs <= now ? SungCount(item, now) : -1;
                var entry = new TuneLayoutItem
                {
                    Banner = item,
                    Left = left,
                    Lit = lit,
                    Alpha = sung ? (item.StartMs <= now && now < item.EndMs ? 1f : .80f) : .42f,
                    Current = false
                };
                if (sung && item.EndMs > now && item.StartMs <= now && current is null)
                {
                    entry.Current = true;
                    current = entry;
                    continue;
                }

                result.Add(entry);
            }
        }

        if (current is { } top)
        {
            var entry = top;
            entry.Current = true;
            result.Add(entry);
        }
    }
}
