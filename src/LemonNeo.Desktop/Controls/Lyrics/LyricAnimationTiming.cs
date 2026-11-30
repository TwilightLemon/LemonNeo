using System.Globalization;
using System.Text;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Presentation timing in UTF-16 source coordinates and absolute playback milliseconds.</summary>
internal readonly record struct LyricAnimationTiming(
    int Start, int Length, double StartTimeMs, double EndTimeMs,
    double LiftStartMs, double LiftDurationMs, bool IsEmphasized)
{
    public const double DefaultDurationMultiplier = 4;

    public static LyricAnimationTiming[] Create(IReadOnlyList<LyricsWord> words, double multiplier,
        IReadOnlySet<int> clusterStarts, IReadOnlySet<(int Start, int End)>? romanizedIntervals = null)
    {
        var atoms = SplitWords(words, clusterStarts, romanizedIntervals);
        var result = new List<LyricAnimationTiming>();
        for (var first = 0; first < atoms.Count;)
        {
            var last = first;
            var start = atoms[first].From;
            var end = atoms[first].To;
            var count = atoms[first].ElementCount;
            var hasLetter = atoms[first].HasLetter;
            while (atoms[last].CanGroup && last + 1 < atoms.Count && atoms[last + 1].CanGroup)
            {
                var next = atoms[++last];
                start = Math.Min(start, next.From);
                end = Math.Max(end, next.To);
                count += next.ElementCount;
                hasLetter |= next.HasLetter;
            }

            var threshold = 500 * multiplier;
            var held = hasLetter && end - start >= threshold &&
                       (atoms[first].Kind == AtomKind.Cjk || count is >= 2 and <= 7) &&
                       (first == last || SungDuration(atoms, first, last) >= threshold);
            for (var i = first; i <= last; i++)
                AddTiming(result, atoms[i], held && atoms[i].To > atoms[i].From,
                    start, end, last > first, clusterStarts);
            first = last + 1;
        }
        return result.ToArray();
    }

    private enum AtomKind { Word, Cjk, Space }

    private sealed record Atom(string Text, int Start, double From, double To, int ElementCount,
        AtomKind Kind, bool HasLetter)
    {
        public bool CanGroup => Kind == AtomKind.Word && To > From;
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

    private static List<Atom> SplitWords(IReadOnlyList<LyricsWord> words, IReadOnlySet<int> clusterStarts,
        IReadOnlySet<(int Start, int End)>? romanizedIntervals)
    {
        var atoms = new List<Atom>();
        var offset = 0;
        foreach (var word in words)
        {
            var elements = StringInfo.ParseCombiningCharacters(word.Text);
            var voicedLength = elements.Count(i => !char.IsWhiteSpace(word.Text, i));
            var consumed = 0;
            var duration = (double)word.EndTimeMs - word.StartTimeMs;
            var keepReading = romanizedIntervals?.Contains((word.StartTimeMs, word.EndTimeMs)) == true;
            for (var first = 0; first < elements.Length;)
            {
                var index = elements[first];
                var kind = Classify(word.Text, index);
                var next = first + 1;
                while (next < elements.Length && Classify(word.Text, elements[next]) == kind &&
                       (kind != AtomKind.Cjk || keepReading || !clusterStarts.Contains(offset + elements[next])))
                    next++;

                var limit = next < elements.Length ? elements[next] : word.Text.Length;
                var text = word.Text[index..limit];
                var from = voicedLength == 0 ? word.StartTimeMs
                    : word.StartTimeMs + duration * consumed / voicedLength;
                if (kind != AtomKind.Space) consumed += next - first;
                var to = voicedLength == 0 ? word.EndTimeMs
                    : word.StartTimeMs + duration * consumed / voicedLength;
                atoms.Add(new(text, offset + index, from, to, next - first, kind,
                    text.EnumerateRunes().Any(Rune.IsLetterOrDigit)));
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

    private static void AddTiming(List<LyricAnimationTiming> result, Atom atom, bool held,
        double groupStart, double groupEnd, bool multiAtom, IReadOnlySet<int> clusterStarts)
    {
        // A reading keeps its source interval for classification. For the visual wave,
        // split only where both the grapheme and the shaped glyph cluster start.
        int[] starts = held ? StringInfo.ParseCombiningCharacters(atom.Text)
            .Where(i => i == 0 || clusterStarts.Contains(atom.Start + i)).ToArray() : [0];
        var duration = atom.To - atom.From;
        var staggered = held && (starts.Length > 1 || multiAtom);
        for (var i = 0; i < starts.Length; i++)
        {
            var end = i + 1 < starts.Length ? starts[i + 1] : atom.Text.Length;
            var from = atom.From + duration * i / starts.Length;
            var to = atom.From + duration * (i + 1) / starts.Length;
            var liftStart = staggered ? groupStart + .42 * (from - groupStart) : from;
            var liftDuration = staggered ? .58 * (groupEnd - groupStart)
                : held ? to - from : Math.Max(1000, to - from);
            result.Add(new(atom.Start + starts[i], end - starts[i], from, to, liftStart, liftDuration, held));
        }
    }

    private static bool IsCjk(int scalar) => scalar is
        >= 0x1100 and <= 0x11FF or >= 0x3040 and <= 0x312F or >= 0x3130 and <= 0x318F or
        >= 0x31A0 and <= 0x31BF or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x9FFF or
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or >= 0xF900 and <= 0xFAFF or
        >= 0xFF66 and <= 0xFFDC or >= 0x1B000 and <= 0x1B16F or >= 0x20000 and <= 0x323AF;

    public double HighlightProgress(double position) => position < StartTimeMs ? 0
        : EndTimeMs <= StartTimeMs ? 1 : Math.Clamp((position - StartTimeMs) / (EndTimeMs - StartTimeMs), 0, 1);

    // All sung units settle at the same small offset. A held note crests and relaxes
    // over its own staggered window, so later letters never snap down with the first.
    public double Lift(double position)
    {
        var t = Math.Clamp((position - LiftStartMs) / LiftDurationMs, 0, 1);
        return .05 * SmoothStep(t) + (IsEmphasized ? .10 * Envelope(t) : 0);
    }

    public double GlowProgress(double position) => IsEmphasized
        ? Envelope(Math.Clamp((position - LiftStartMs) / LiftDurationMs, 0, 1)) : 0;

    private static double Envelope(double t) => SmoothStep(t / .42) * SmoothStep((1 - t) / .58);
    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
