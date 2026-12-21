using System.Globalization;
using System.Text;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tilt;

/// <summary>One row of the Tilt composition: its text, where it starts in the source line and its typographic role.</summary>
internal readonly record struct TiltSegment(string Text, int CharOffset, bool IsTilt, bool IsShortLastLine);

/// <summary>Stage-space metrics of a composed Tilt block; decor and the hit target are derived from these.</summary>
internal readonly record struct TiltComposition(
    float CenterX, float CenterY, float BlockLeft, float BlockTop, float BlockRight, float BlockBottom,
    float Row0CenterX, float Row0CenterY, float Row0Width, float Size, float Progress, bool HasAux);

/// <summary>
/// Text layout for 倾诉 / Tilt, rebuilt from the behaviour of folia-major's Tilt style: a probabilistic 1–4 row
/// count seeded by line timing, natural break selection (punctuation, phrase starters, function words, word starts,
/// whitespace for Latin scripts), one lighter italic "tilt" row with a seeded probability, a boosted short last row,
/// and reflow when a single row would outgrow the stage.
/// </summary>
internal static class TiltLayout
{
    /// <summary>Chance multiplier for splitting a line (folia default 0.75).</summary>
    public const float SplitProbability = .75f;

    /// <summary>Chance that a row becomes the italic, staggered "tilt" row (folia default 0.35).</summary>
    public const float TiltStyleProbability = .35f;

    /// <summary>
    /// Reflow threshold: a row wider than this fraction of the text box makes the line split into one more row.
    /// folia uses 1.6 at a 90 px cap; Tilt here runs a larger display scale (and a slightly narrower 82% box), so
    /// rows are reflowed a little earlier to keep every row large and balanced instead of shrinking the whole line.
    /// </summary>
    public const float ResplitThreshold = 1.12f;

    /// <summary>Short last rows are set 18% larger in folia; the same boost is applied to normal-weight last rows.</summary>
    public const float ShortLastBoost = 1.18f;

    private const int CharReference = 20;
    private const int LogOffset = 4;

    private static readonly char[] BreakAfterParticles =
        ['的', '了', '着', '过', '吗', '呢', '吧', '啊', '呀', '哦', '啦', '嘛', '地', '得'];

    private static readonly char[] ResultComplements = ['完', '起', '住', '成', '开'];

    private static readonly char[] BreakBefore =
        ['在', '把', '被', '让', '给', '和', '与', '跟', '从', '向', '对', '为', '以', '于', '比', '将',
         '再', '又', '还', '也', '都', '就', '才', '只', '却', '但', '而', '已', '曾', '正', '刚', '最', '更',
         '太', '很', '真', '好'];

    private static readonly string[] StrongStarters =
    [
        "但是", "可是", "不过", "因为", "所以", "如果", "然后", "于是", "突然", "忽然", "终于", "依然", "仍然",
        "慢慢", "轻轻", "悄悄", "默默", "静静", "原来", "其实", "只是", "还是", "就是", "我们", "你们", "他们",
        "她们", "它们", "大家", "自己", "一直", "一起", "已经", "一定", "一样", "一切", "什么", "怎么", "为什么",
        "时候", "以后", "之前", "之后", "也许", "或许", "大概", "好像", "仿佛", "就像", "只有", "只要", "无论",
        "不管", "即使", "虽然", "尽管", "而且", "并且", "或者", "要是", "假如", "万一", "直到", "为了", "关于",
        "对于", "随着", "通过", "按照", "根据", "除了", "一边", "一面", "所有", "每当", "每次"
    ];

    private static readonly char[] VerbStems =
        ['落', '走', '跑', '飞', '流', '飘', '吹', '涌', '掉', '沉', '升', '降', '进', '出', '回', '转', '爬', '滚', '冲', '滑', '伸', '看', '听', '说', '想', '找', '等'];

    private static readonly char[] Directionals =
        ['进', '出', '入', '到', '上', '下', '来', '去', '起', '回', '过', '走', '落', '在', '开', '成', '完'];

    private static readonly char[] PunctuationEnd =
        ['。', '！', '？', '!', '?', '…', '；', ';', '，', '、', ','];

    private static readonly HashSet<char> ClosingPunctuation =
        ['”', '’', '」', '』', '》', '〉', '】', '〕', '）', ')', ']', '}', '、', '，', '。', '！', '？', '；', '：', '…', ',', '.', '!', '?', ';', ':'];

    private static readonly HashSet<char> OpeningPunctuation =
        ['“', '‘', '「', '『', '《', '〈', '【', '〔', '（', '(', '[', '{'];

    // English words that naturally open a new phrase (prepositions, conjunctions, relatives); a break before one
    // keeps "into the sea" / "of summer" / "without losing its rhythm" together instead of orphaning them.
    private static readonly HashSet<string> EnglishPhraseStart = new(StringComparer.Ordinal)
    {
        "and", "or", "but", "so", "if", "when", "while", "because", "that", "which", "who", "whose", "where", "how",
        "than", "as", "with", "without", "into", "onto", "from", "for", "of", "in", "on", "at", "by", "to", "about",
        "over", "under", "through", "after", "before", "between", "behind", "around", "across", "along", "among",
        "against", "up", "down", "out", "off", "near"
    };

    /// <summary>Unbiased [0,1) roll for a line/detail pair; deterministic for a given document and line.</summary>
    public static float Roll(int seed, int offset) => FoliaMath.Hash(seed, offset);

    /// <summary>Seed for one line's layout: document seed, line start (as in folia, which seeds with startTime) and index.</summary>
    public static int LineSeed(in FoliaFrame frame, double lineStartMs, int index)
    {
        unchecked
        {
            return (int)((uint)frame.Seed * 2654435761u + (uint)Math.Round(lineStartMs) * 40503u +
                         (uint)(index + 1) * 7919u);
        }
    }

    /// <summary>folia's <c>determineLineCount</c>: log-scaled character count, ±30% seeded jitter, split probability.</summary>
    public static int DetermineLineCount(int charCount, int seed)
    {
        charCount = Math.Max(0, charCount);
        var normalized = MathF.Log(charCount + LogOffset) / MathF.Log(CharReference + LogOffset);
        var jitter = Roll(seed, 1) * .6f + .7f;
        var score = normalized * jitter * SplitProbability;
        if (score < .45f) return 1;
        if (score < 1.05f) return 2;
        if (score < 1.70f) return 3;
        return 4;
    }

    /// <summary>True when the line only carries ellipses / dots; such lines stay a single row.</summary>
    public static bool IsEllipsisOnly(string text)
    {
        if (text.Length == 0) return false;
        foreach (var ch in text)
            if (ch is not ('.' or '…' or '·' or '。' or ' ' or '\u3000'))
                return false;
        return true;
    }

    /// <summary>
    /// Compose rows for one lyric line. <paramref name="wordStarts"/> holds UTF-16 indices at which provider words
    /// (or whitespace tokens) begin; those positions are favoured as break opportunities so row reveals land on
    /// the same beats as the sung words. Pass <paramref name="forcedCount"/> + <paramref name="resplit"/> when
    /// reflowing an overflowing line (which re-rolls the tilt row the way folia's resplit does).
    /// </summary>
    public static TiltSegment[] Compose(string text, int lineSeed, HashSet<int> wordStarts, int? forcedCount = null,
        bool resplit = false)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return [];

        List<(int Start, int End)> ranges;
        if (forcedCount is null && IsEllipsisOnly(trimmed))
        {
            var start = text.IndexOf(trimmed, StringComparison.Ordinal);
            if (start < 0) start = 0;
            ranges = [(start, start + trimmed.Length)];
        }
        else
        {
            var count = Math.Clamp(forcedCount ?? DetermineLineCount(trimmed.Length, lineSeed), 1, 4);
            ranges = SplitNatural(text, count, lineSeed, wordStarts);
        }

        if (ranges.Count == 0) return [];
        var tiltIndex = resplit ? PickResplitTilt(ranges.Count, lineSeed) : PickTiltRow(ranges.Count, lineSeed);

        var result = new List<TiltSegment>(ranges.Count);
        for (var i = 0; i < ranges.Count; i++)
        {
            var (start, end) = ranges[i];
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (end <= start) continue;
            result.Add(new TiltSegment(text[start..end], start, i == tiltIndex, false));
        }

        if (result.Count >= 2)
        {
            var last = result[^1];
            var previous = result[^2];
            if (!last.IsTilt && last.Text.Length <= 2 && last.Text.Length * 2 <= previous.Text.Length)
                result[^1] = last with { IsShortLastLine = true };
        }

        return result.ToArray();
    }

    private static int PickTiltRow(int count, int seed)
    {
        var candidates = new List<int>(count);
        for (var i = 0; i < count; i++)
            if (Roll(seed, 100 + i) < TiltStyleProbability)
                candidates.Add(i);
        if (candidates.Count == 0) return -1;
        var pick = Math.Clamp((int)(Roll(seed, 200) * candidates.Count), 0, candidates.Count - 1);
        return candidates[pick];
    }

    private static int PickResplitTilt(int count, int seed)
    {
        if (count <= 0 || Roll(seed, 300) >= TiltStyleProbability) return -1;
        return Math.Clamp((int)(Roll(seed, 301) * count), 0, count - 1);
    }

    /// <summary>
    /// Greedy natural splitting: repeatedly cut the row that most needs it (longest × best break quality) at its
    /// best internal boundary nearest the middle. Punctuation, spaces and word starts score highest; CJK breaks
    /// prefer particles, clause starters and phrase boundaries while avoiding verb–complement and bracket splits.
    /// </summary>
    private static List<(int Start, int End)> SplitNatural(string text, int target, int seed, HashSet<int> wordStarts)
    {
        var lo = 0;
        var hi = text.Length;
        while (lo < hi && char.IsWhiteSpace(text[lo])) lo++;
        while (hi > lo && char.IsWhiteSpace(text[hi - 1])) hi--;
        var units = new List<(int Start, int End)> { (lo, hi) };
        if (target <= 1 || hi - lo < 2) return units;

        var clusterStarts = new HashSet<int>();
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) clusterStarts.Add(elements.ElementIndex);

        while (units.Count < target)
        {
            var bestUnit = -1;
            var bestPos = -1;
            var bestPriority = float.NegativeInfinity;
            for (var u = 0; u < units.Count; u++)
            {
                var (a, b) = units[u];
                if (b - a < 2) continue;
                if (!TryBestBreak(text, a, b, seed, wordStarts, clusterStarts, out var split, out var quality)) continue;
                var priority = (b - a) * (.72f + .28f * quality);
                if (priority > bestPriority)
                {
                    bestPriority = priority;
                    bestUnit = u;
                    bestPos = split;
                }
            }

            if (bestUnit < 0 || bestPos <= units[bestUnit].Start || bestPos >= units[bestUnit].End) break;
            var (ua, ub) = units[bestUnit];
            units[bestUnit] = (ua, bestPos);
            units.Insert(bestUnit + 1, (bestPos, ub));
        }

        return units;
    }

    private static bool TryBestBreak(string text, int a, int b, int seed, HashSet<int> wordStarts,
        HashSet<int> clusterStarts, out int split, out float quality)
    {
        split = -1;
        quality = float.NegativeInfinity;
        var mid = (a + b) * .5f;
        var half = MathF.Max(1f, (b - a) * .5f);
        var bestScore = float.NegativeInfinity;

        for (var p = a + 1; p < b; p++)
        {
            if (!clusterStarts.Contains(p)) continue;
            var prev = text[p - 1];
            var next = text[p];
            var prevSpace = char.IsWhiteSpace(prev);
            var nextSpace = char.IsWhiteSpace(next);
            if (!prevSpace && !nextSpace && OpeningPunctuation.Contains(prev)) continue;
            if (ClosingPunctuation.Contains(next)) continue;
            if (OpeningPunctuation.Contains(prev)) continue;
            if (prevSpace && nextSpace) continue;

            var prevLatin = IsLatinWordChar(prev);
            var nextLatin = IsLatinWordChar(next);
            var prevCjk = IsCjk(prev);
            var nextCjk = IsCjk(next);
            var q = 0f;

            if (prevSpace || nextSpace)
            {
                q = .95f;
                var wordStart = p;
                while (wordStart < b && char.IsWhiteSpace(text[wordStart])) wordStart++;
                if (wordStart < b && IsLatinWordChar(text[wordStart]))
                {
                    var wordEnd = wordStart;
                    while (wordEnd < b && IsLatinWordChar(text[wordEnd])) wordEnd++;
                    var word = text[wordStart..wordEnd].ToLowerInvariant();
                    if (EnglishPhraseStart.Contains(word)) q = MathF.Min(1f, q + .04f);
                    // Keep a preposition with its gerund: "without / losing", "by / falling" reads worse.
                    var k = p - 1;
                    while (k >= a && char.IsWhiteSpace(text[k])) k--;
                    var end = k + 1;
                    while (k >= a && IsLatinWordChar(text[k])) k--;
                    var previousWord = k + 1 < end ? text[(k + 1)..end].ToLowerInvariant() : string.Empty;
                    if (EnglishPhraseStart.Contains(previousWord) && word.Length > 4 &&
                        word.EndsWith("ing", StringComparison.Ordinal))
                        q *= .55f;
                }
            }
            else if (PunctuationEnd.Contains(prev))
            {
                q = 1f;
            }
            else if (prevLatin && nextLatin)
            {
                continue;
            }
            else if ((prevLatin && nextCjk) || (prevCjk && nextLatin))
            {
                q = .80f;
            }
            else if (prevCjk && nextCjk)
            {
                q = .52f;
                if (BreakAfterParticles.Contains(prev)) q = MathF.Max(q, .78f);
                if (ResultComplements.Contains(prev)) q = MathF.Max(q, .64f);
                if (BreakBefore.Contains(next)) q = MathF.Max(q, .72f);
                for (var s = 0; s < StrongStarters.Length; s++)
                {
                    var starter = StrongStarters[s];
                    if (p + starter.Length <= b && string.CompareOrdinal(text, p, starter, 0, starter.Length) == 0)
                    {
                        q = MathF.Max(q, .84f);
                        break;
                    }
                }

                // Do not tear a verb from its directional complement (落|进, 回|到, 下|到 ...).
                if (VerbStems.Contains(prev) && Directionals.Contains(next)) q *= .38f;
            }
            else
            {
                q = .62f;
            }

            if (q <= 0f) continue;
            if (wordStarts.Contains(p)) q = MathF.Min(1f, q + .24f);
            var balance = 1f - MathF.Abs(p - mid) / half * .70f;
            var score = q * balance + (Roll(seed + p, 77) - .5f) * .006f;
            if (score > bestScore)
            {
                bestScore = score;
                split = p;
                quality = q * balance;
            }
        }

        return split > a && split < b;
    }

    private static bool IsLatinWordChar(char c) => c < 0x80 && (char.IsLetterOrDigit(c) || c is '\'' or '-' or '_');

    private static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or
        >= '\uac00' and <= '\ud7af' or >= '\uf900' and <= '\ufaff';
}
