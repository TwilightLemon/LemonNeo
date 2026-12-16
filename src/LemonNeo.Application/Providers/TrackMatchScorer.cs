using System.Text;
using System.Text.RegularExpressions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

internal static partial class TrackMatchScorer
{
    public static (double Confidence, string Level) Compare(Track original, Track candidate)
    {
        // A partial identity collision (e.g. matching MID but a different numeric ID) is unsafe.
        var (shared, conflict) = CompareIdentities(original, candidate);
        if (!conflict && (original.Id == candidate.Id || shared)) return (1, "Same ID");

        // The original determines which evidence is available. Dropping a missing candidate
        // field from the denominator would let a sparse result tie a confirmed release.
        var title = CompareTitle(original.Title, candidate.Title);
        var artists = NormalizeArtists(original);
        var candidateArtists = NormalizeArtists(candidate);
        var artist = artists.Count > 0 && candidateArtists.Count > 0
            ? (double)artists.Count(candidateArtists.Contains) / Math.Max(artists.Count, candidateArtists.Count)
            : (double?)null;
        var album = CompareAlbum(original.Album?.Title, candidate.Album?.Title);
        var duration = CompareDuration(original.Duration, candidate.Duration);
        var confidence = title * 0.48;
        var weight = 0.48;
        Add(artist, 0.42);
        Add(duration, 0.25);
        Add(album, 0.08);
        confidence /= weight;

        if (title < 0.82) confidence = Math.Min(confidence, 0.69);
        if (artist is null or < 1) confidence = Math.Min(confidence, 0.79);
        if (conflict) return (Math.Min(confidence, 0.74), "Different song ID");

        var editions = Editions(original);
        if (!editions.SetEquals(Editions(candidate)) ||
            editions.Count > 0 && EditionTitle(original.Title) != EditionTitle(candidate.Title))
            return (Math.Min(confidence, 0.74), "Different edition");
        if (duration is 0) return (Math.Min(confidence, 0.74), "Different duration");
        if (duration is 0.5) confidence = Math.Min(confidence, 0.84);

        return (Math.Min(confidence, 0.99), confidence switch
        {
            >= 0.90 => "High",
            >= 0.85 => "Likely",
            > 0 => "Possible",
            _ => "No match"
        });

        void Add(double? value, double fieldWeight)
        {
            if (value is not { } score) return;
            confidence += score * fieldWeight;
            weight += fieldWeight;
        }
    }

    internal static string SearchText(string text)
    {
        // Strip balanced annotations only. Preserve unpaired brackets and the original text
        // when the entire title is enclosed. Do not normalize the user's explicit search input.
        var result = text;
        for (var depth = 0; depth < 8; depth++)
        {
            var next = Annotation().Replace(result, match =>
                match.Index == 0 && match.Length < result.Length && char.IsLetterOrDigit(result[match.Length])
                    ? match.Value : " ");
            if (next == result) break;
            result = next;
        }
        return string.IsNullOrWhiteSpace(result) ? text.Trim() : WhiteSpace().Replace(result.Trim(), " ");
    }

    private static double CompareTitle(string left, string right)
    {
        var fullLeft = Normalize(left);
        var fullRight = Normalize(right);
        if (fullLeft.Length == 0 || fullRight.Length == 0) return 0;
        if (fullLeft == fullRight) return 1;

        var baseLeft = Normalize(TitleSuffix().Replace(left.Normalize(NormalizationForm.FormKC), ""));
        var baseRight = Normalize(TitleSuffix().Replace(right.Normalize(NormalizationForm.FormKC), ""));
        if (baseLeft.Length > 0 && baseLeft == baseRight) return 0.88;
        var simpleLeft = Normalize(SearchText(left));
        if (simpleLeft.Length > 0 && simpleLeft == Normalize(SearchText(right))) return 0.88;
        return Similarity(fullLeft, fullRight);
    }

    private static double? CompareAlbum(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left)) return null;
        const double unconfirmedRelease = 0.4;
        if (string.IsNullOrWhiteSpace(right)) return unconfirmedRelease;
        // A deluxe/radio reissue can share title, artist and millisecond duration with the
        // original. Reserve enough of the album weight to distinguish an exact release.
        var similarity = CompareTitle(left, right);
        return similarity == 1 ? 1 : similarity * unconfirmedRelease;
    }

    private static double? CompareDuration(TimeSpan? left, TimeSpan? right)
    {
        if (left is not { TotalSeconds: > 0 } actual) return null;
        if (right is not { TotalSeconds: > 0 } candidate) return 0.8;
        var difference = Math.Abs((actual - candidate).TotalSeconds);
        return difference switch
        {
            <= 0.7 => 1,
            <= 2 => 0.96,
            <= 5 => 0.85,
            <= 8 => 0.5,
            _ => 0
        };
    }

    private static double Similarity(string left, string right)
    {
        var length = Math.Max(left.Length, right.Length);
        if (length is < 4 or > 256 || Math.Abs(left.Length - right.Length) > length / 2) return 0;
        var row = new int[right.Length + 1];
        for (var j = 0; j < row.Length; j++) row[j] = j;
        for (var i = 0; i < left.Length; i++)
        {
            var diagonal = row[0]++;
            for (var j = 0; j < right.Length; j++)
            {
                var above = row[j + 1];
                row[j + 1] = Math.Min(Math.Min(above, row[j]) + 1, diagonal + (left[i] == right[j] ? 0 : 1));
                diagonal = above;
            }
        }
        return 1d - (double)row[^1] / length;
    }

    private static (bool Shared, bool Conflict) CompareIdentities(Track original, Track candidate)
    {
        var shared = false;
        foreach (var ns in candidate.ExternalIdentities.GroupBy(g => g.Namespace, StringComparer.OrdinalIgnoreCase))
        {
            var comparable = false;
            var matched = false;
            foreach (var left in original.ExternalIdentities.Where(g => ns.Key.Equals(g.Namespace,
                         StringComparison.OrdinalIgnoreCase)))
            foreach (var right in ns)
            {
                var common = left.Ids.Where(id => IsSongId(id) && right.GetValue(id.Kind) is not null).ToArray();
                if (common.Length == 0) continue;
                comparable = true;
                if (common.All(id => right.GetValue(id.Kind) == id.Value)) matched = true;
            }
            if (comparable && !matched) return (false, true);
            shared |= matched;
        }
        return (shared, false);
    }

    private static bool IsSongId(ExternalMusicId id) => !string.IsNullOrWhiteSpace(id.Value) &&
        (string.Equals(id.Kind, "song-id", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(id.Kind, "song-mid", StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> NormalizeArtists(Track track) =>
        track.Artists.SelectMany(artist => ArtistSeparator().Split(SearchText(artist.Name)))
            .Select(Normalize).Where(name => name.Length > 0).ToHashSet();

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormKC).EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) text.Append(Rune.ToUpperInvariant(rune).ToString());
        return text.ToString();
    }

    // Normalize equivalent version labels without dropping the venue, year or remix artist.
    private static string EditionTitle(string title) =>
        Normalize(EditionPattern().Replace(title.Normalize(NormalizationForm.FormKC), EditionName));

    private static HashSet<string> Editions(Track track) => EditionPattern()
        .Matches($"{track.Title} {track.Album?.Title}".Normalize(NormalizationForm.FormKC))
        .Select(EditionName).ToHashSet();

    private static string EditionName(Match match) => match.Value.ToUpperInvariant() switch
    {
        "现场" or "現場" or "现场版" or "現場版" or "演唱会" or "演唱會" or "LIVE版" => "LIVE",
        "混音" => "REMIX",
        "伴奏" or "伴奏版" or "OFF VOCAL" or "INST" => "INSTRUMENTAL",
        "日语版" or "日文版" or "日語版" or "JAPANESE VER" or "JPN VER" => "JAPANESE VERSION",
        "韩语版" or "韓語版" or "KOREAN VER" => "KOREAN VERSION",
        "英文版" or "英语版" or "ENGLISH VER" => "ENGLISH VERSION",
        "国语版" or "國語版" or "普通话版" or "MANDARIN VER" => "MANDARIN VERSION",
        "粤语版" or "粵語版" or "广东话版" or "CANTONESE VER" => "CANTONESE VERSION",
        "翻唱版" => "COVER",
        "REMASTERED" => "REMASTER",
        "TAYLOR’S VERSION" => "TAYLOR'S VERSION",
        var edition => edition
    };

    [GeneratedRegex(@"\b(?:live|remix|acoustic|instrumental|karaoke|demo|cover|remaster(?:ed)?|radio edit|off vocal|inst|sped up|slowed|reverb|clean|taylor[’']s version|part\s+(?:[ivx]+|\d+)|(?:japanese|jpn|korean|english|mandarin|cantonese) ver(?:sion)?)\b" +
        @"|日语版|日文版|日語版|韩语版|韓語版|英文版|英语版|国语版|國語版|普通话版|粤语版|粵語版|广东话版" +
        @"|加速版|降速版|现场版?|現場版?|live版|演唱会|演唱會|混音|伴奏版?|翻唱版|DJ版|钢琴版|鋼琴版|纯音乐|純音樂|铃声版|片段版",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionPattern();

    [GeneratedRegex(@"(?:\s*(?:\([^()]+\)|\[[^\[\]]+\]|【[^【】]+】)|\s+[-–—]\s+.+)+\s*$")]
    private static partial Regex TitleSuffix();

    [GeneratedRegex(@"\([^()（）\[\]【】]*\)|（[^()（）\[\]【】]*）|\[[^()（）\[\]【】]*\]|【[^()（）\[\]【】]*】|［[^［］]*］")]
    private static partial Regex Annotation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"\s+(?:/|&|＆|／)\s+|[;；、]")]
    private static partial Regex ArtistSeparator();
}
