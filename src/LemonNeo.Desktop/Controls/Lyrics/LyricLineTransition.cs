namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Desktop lyric fades follow the song clock, including pauses, seeks and timing corrections.</summary>
internal static class LyricLineTransition
{
    private const double FadeInMs = 320;
    private const double FadeOutMs = 360;

    public static double Opacity(double position, double start, double? end, double boundary)
    {
        if (position <= start) return 0;

        // The next line (or track end) is a hard boundary. When a provider omits
        // the end time, or two lines overlap, finish fading before replacing the row.
        if (boundary <= start) boundary = double.PositiveInfinity;
        var finish = end > start ? Math.Min(end.Value, boundary) : boundary;
        var duration = finish - start;
        var fadeIn = Math.Min(FadeInMs, duration * .25);
        if (position < start + fadeIn)
        {
            var remaining = 1 - (position - start) / fadeIn;
            return 1 - remaining * remaining * remaining;
        }

        // Spend the fade in the rest after the last syllable whenever possible.
        // Keep a clear middle section even for very short, back-to-back lines.
        var fadeOut = Math.Min(FadeOutMs, duration * .25);
        var fadeEnd = Math.Min(finish + fadeOut, boundary);
        if (position >= fadeEnd) return 0;
        if (position <= fadeEnd - fadeOut) return 1;
        var t = (fadeEnd - position) / fadeOut;
        return t * t * (3 - 2 * t);
    }
}
