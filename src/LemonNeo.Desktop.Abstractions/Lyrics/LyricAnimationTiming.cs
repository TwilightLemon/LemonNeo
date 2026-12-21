using System.Globalization;
using System.Text;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Desktop.Abstractions.Lyrics;

/// <summary>Presentation timing in UTF-16 source coordinates and absolute playback milliseconds.</summary>
public readonly record struct LyricAnimationTiming(
    int Start, int Length, double StartTimeMs, double EndTimeMs,
    double LiftStartMs, double LiftEndMs, bool IsEmphasized,
    double SweepStartMs, double SweepEndMs, int WordStart)
{
    public const double DefaultDurationMultiplier = 2;
    private const double MinimumHoldMs = 1500;
    private const double LocalDurationRatio = 1.6;
    private const int NeighboursPerSide = 3;

    public static LyricAnimationTiming[] Create(IReadOnlyList<LyricsWord> words, double multiplier,
        IReadOnlyDictionary<int, double> advances, IReadOnlySet<(int Start, int End)>? romanizedIntervals = null)
    {
        var atoms = SplitWords(words, advances, romanizedIntervals);
        var result = new List<LyricAnimationTiming>();
        var groups = GroupWords(atoms);
        var minimum = Math.Max(MinimumHoldMs, 500 * multiplier);
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            var first = atoms[group.First];
            var threshold = group.Duration >= minimum
                ? Math.Max(minimum, LocalMedian(groups, index) * LocalDurationRatio)
                : minimum;
            var held = group.Duration >= threshold &&
                       (first.Kind == AtomKind.Cjk || group.ElementCount is >= 2 and <= 7);
            for (var i = group.First; i <= group.Last; i++)
            {
                var atom = atoms[i];
                // In a long word or one-letter vocal, require a sustained syllable
                // of its own. It must still stand out at the local singing speed.
                var sustained = atom.ElementCount > 0 && atom.To - atom.From >= Math.Max(1.5 * minimum, threshold);
                AddTiming(result, atom, held || sustained, held ? first.Start : atom.Start,
                    held ? group.From : atom.From, held ? group.To : atom.To, advances);
            }
        }
        return result.ToArray();
    }

    private readonly record struct WordGroup(int First, int Last, double From, double To,
        int ElementCount, double Duration);

    // Compare like units even when the provider splits a western word into syllables.
    // CJK characters with independent timestamps remain separate groups.
    private static List<WordGroup> GroupWords(List<Atom> atoms)
    {
        var groups = new List<WordGroup>(atoms.Count);
        for (var first = 0; first < atoms.Count;)
        {
            var last = first;
            var start = atoms[first].From;
            var end = atoms[first].To;
            var count = atoms[first].ElementCount;
            while (atoms[last].CanGroup && last + 1 < atoms.Count && atoms[last + 1].CanGroup)
            {
                var next = atoms[++last];
                start = Math.Min(start, next.From);
                end = Math.Max(end, next.To);
                count += next.ElementCount;
            }

            var duration = first == last ? end - start : SungDuration(atoms, first, last);
            groups.Add(new(first, last, start, end, count, count > 0 ? Math.Max(0, duration) : 0));
            first = last + 1;
        }
        return groups;
    }

    private static double LocalMedian(List<WordGroup> groups, int index)
    {
        Span<double> samples = stackalloc double[2 * NeighboursPerSide];
        var count = 0;
        for (var direction = -1; direction <= 1; direction += 2)
        {
            var limit = count + NeighboursPerSide;
            for (var i = index + direction; i >= 0 && i < groups.Count && count < limit; i += direction)
            {
                if (groups[i].Duration > 0)
                    samples[count++] = groups[i].Duration;
            }
        }

        // A single neighbour is too little evidence to raise the minimum.
        if (count < 2) return 0;
        samples[..count].Sort();
        return (samples[(count - 1) / 2] + samples[count / 2]) / 2;
    }

    private enum AtomKind { Word, Cjk, Space }

    private sealed record Atom(string Text, int Start, double From, double To, int ElementCount, AtomKind Kind)
    {
        public bool CanGroup => Kind == AtomKind.Word && ElementCount > 0 && To > From;
    }

    // Providers may leave a rest between syllables or give two syllables overlapping
    // timestamps. Only the union of sung intervals contributes evidence for a hold.
    private static double SungDuration(List<Atom> atoms, int first, int last)
    {
        var duration = 0d;
        var coveredUntil = double.NegativeInfinity;
        foreach (var atom in atoms.GetRange(first, last - first + 1).OrderBy(a => a.From))
        {
            duration += Math.Max(0, atom.To - Math.Max(atom.From, coveredUntil));
            coveredUntil = Math.Max(coveredUntil, atom.To);
        }
        return duration;
    }

    private static List<Atom> SplitWords(IReadOnlyList<LyricsWord> words, IReadOnlyDictionary<int, double> advances,
        IReadOnlySet<(int Start, int End)>? romanizedIntervals)
    {
        var atoms = new List<Atom>();
        var offset = 0;
        foreach (var word in words)
        {
            var elements = StringInfo.ParseCombiningCharacters(word.Text);
            // Attached punctuation has no singing time (e.g. a final CJK vowel plus a comma).
            bool IsVoiced(int i) => Rune.TryGetRuneAt(word.Text, i, out var rune) && Rune.IsLetterOrDigit(rune);
            var voicedLength = elements.Count(IsVoiced);
            var consumed = 0;
            var duration = (double)word.EndTimeMs - word.StartTimeMs;
            var keepReading = romanizedIntervals?.Contains((word.StartTimeMs, word.EndTimeMs)) == true;
            for (var first = 0; first < elements.Length;)
            {
                var index = elements[first];
                var kind = Classify(word.Text, index);
                var next = first + 1;
                while (next < elements.Length && Classify(word.Text, elements[next]) == kind &&
                       (kind != AtomKind.Cjk || keepReading || !advances.ContainsKey(offset + elements[next])))
                    next++;

                var limit = next < elements.Length ? elements[next] : word.Text.Length;
                var text = word.Text[index..limit];
                var from = voicedLength == 0 ? word.StartTimeMs
                    : word.StartTimeMs + duration * consumed / voicedLength;
                var count = 0;
                for (var i = first; i < next; i++)
                    if (IsVoiced(elements[i])) count++;
                consumed += count;
                var to = voicedLength == 0 ? word.EndTimeMs
                    : word.StartTimeMs + duration * consumed / voicedLength;
                atoms.Add(new(text, offset + index, from, to, count, kind));
                first = next;
            }
            offset += word.Text.Length;
        }
        return atoms;
    }

    private static AtomKind Classify(string text, int index)
    {
        if (char.IsWhiteSpace(text, index)) return AtomKind.Space;
        return Rune.TryGetRuneAt(text, index, out var rune) && IsCjk(rune.Value)
            ? AtomKind.Cjk : AtomKind.Word;
    }

    private static void AddTiming(List<LyricAnimationTiming> result, Atom atom, bool held, int wordStart,
        double groupStart, double groupEnd, IReadOnlyDictionary<int, double> advances)
    {
        var duration = atom.To - atom.From;
        if (!held || duration <= 0)
        {
            result.Add(new(atom.Start, atom.Text.Length, atom.From, atom.To, atom.From,
                atom.From + Math.Max(1000, duration), false, atom.From, atom.To, atom.Start));
            return;
        }

        // Use advances from the shaped line. A wide ligature and a narrow letter
        // see the same sweep speed, including in sideways vertical runs.
        var starts = StringInfo.ParseCombiningCharacters(atom.Text)
            .Where(i => i == 0 || advances.GetValueOrDefault(atom.Start + i) > 0).ToArray();
        var widths = new double[starts.Length];
        var cluster = 0;
        for (var i = 0; i < atom.Text.Length; i++)
        {
            if (cluster + 1 < starts.Length && i == starts[cluster + 1]) cluster++;
            widths[cluster] += Math.Max(0, advances.GetValueOrDefault(atom.Start + i));
        }
        var total = widths.Sum();
        var consumed = 0d;
        var from = atom.From;
        for (var i = 0; i < starts.Length; i++)
        {
            var end = i + 1 < starts.Length ? starts[i + 1] : atom.Text.Length;
            consumed += widths[i];
            var fraction = total > 0 ? consumed / total : (i + 1d) / starts.Length;
            var to = i + 1 == starts.Length ? atom.To : atom.From + duration * fraction;
            if (to <= from)
            {
                // A ligature spanning provider tokens may already belong to the previous token.
                result.Add(new(atom.Start + starts[i], end - starts[i], from, to,
                    from, from + 1000, false, atom.From, atom.To, atom.Start));
                continue;
            }
            result.Add(new(atom.Start + starts[i], end - starts[i], from, to,
                groupStart, groupEnd, true, atom.From, atom.To, wordStart));
            from = to;
        }
    }

    private static bool IsCjk(int scalar) => scalar is
        >= 0x1100 and <= 0x11FF or >= 0x3040 and <= 0x312F or >= 0x3130 and <= 0x318F or
        >= 0x31A0 and <= 0x31BF or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x9FFF or
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or >= 0xF900 and <= 0xFAFF or
        >= 0xFF66 and <= 0xFFDC or >= 0x1B000 and <= 0x1B16F or >= 0x20000 and <= 0x323AF;

    public (double Highlight, double Lift, double Glow, double Scale) Sample(double position)
    {
        var duration = LiftEndMs - LiftStartMs;
        var phase = Math.Clamp((position - LiftStartMs) / duration, 0, 1);
        if (!IsEmphasized)
        {
            var progress = EndTimeMs > StartTimeMs
                ? Math.Clamp((position - StartTimeMs) / (EndTimeMs - StartTimeMs), 0, 1)
                : position >= StartTimeMs ? 1d : 0d;
            return (progress, .05 * SmoothStep(phase), 0, 1);
        }

        // The colour edge follows the source syllable. Allow the feather to
        // cross glyph boundaries, but keep the start and end of the syllable fixed.
        var edge = position;
        if (position > SweepStartMs && position < SweepEndMs)
        {
            var sweep = (position - SweepStartMs) / (SweepEndMs - SweepStartMs);
            edge += .32 * sweep * (SweepEndMs - position);
        }
        var highlight = position <= SweepStartMs ? 0 : position >= SweepEndMs ? 1
            : (edge - StartTimeMs) / (EndTimeMs - StartTimeMs);

        // A short lead-in keeps neighbouring glyphs moving together. Delay the
        // far end more, using the shaped sweep position so ligatures stay intact.
        var offset = (StartTimeMs - LiftStartMs) / duration;
        var delay = .36 * offset * offset;
        var localPhase = Math.Clamp((phase - delay) / (1 - delay), 0, 1);
        var center = (StartTimeMs + EndTimeMs) / 2;
        var along = (center - LiftStartMs) / duration;
        var strength = SmoothStep((duration - 900) / 1600);
        var arcPhase = localPhase + (.65 - .78 * along) * localPhase * (1 - localPhase);
        var height = .04 + (.025 + .045 * strength) * (1 - along);
        var distance = (edge - center) / duration;
        var ripple = SmoothStep(1 - Math.Abs(distance) / .62);
        var lift = .05 * SmoothStep(localPhase / .55) + Arch(arcPhase) * (height + .012 * ripple);

        // Keep a shared scale for kerning, but let the light travel with the lift.
        var swell = Arch(phase + .32 * phase * (1 - phase));
        var light = SmoothStep(1 - Math.Abs(distance) / (distance > 0 ? .95 : .45));
        var glow = swell * (.16 + .84 * light) * SmoothStep(localPhase / .18);
        return (highlight, lift, glow, 1 + (.035 + .012 * strength) * swell);
    }

    private static double Arch(double phase)
    {
        var arc = 4 * phase * (1 - phase);
        return arc * arc;
    }

    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
