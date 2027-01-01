namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Desktop lyric fades follow the song clock, including pauses, seeks and timing corrections.</summary>
internal static class LyricLineTransition
{
    private const double FadeInMs = 320;
    internal const double FadeOutMs = 360;
    private const double PauseMs = 100;

    // A rest can reveal the next line before its first syllable. Use the same
    // timestamp on both sides of that syllable so the fade never starts twice.
    public static double PreviewStart(double start, double? end, double nextStart)
    {
        if (end is not { } finish || finish <= start || finish >= nextStart) return nextStart;
        var fadeEnd = finish + FadeOutDuration(finish - start);
        return fadeEnd + PauseMs + FadeInMs <= nextStart
            ? fadeEnd + PauseMs
            : Math.Min(fadeEnd, nextStart);
    }

    private static double FadeOutDuration(double duration) => Math.Min(FadeOutMs, duration * .25);

    public static double Opacity(double position, double start, double? end, double boundary, double? preview = null)
    {
        var displayStart = preview ?? start;
        if (position <= displayStart) return 0;

        // The next line (or track end) is a hard boundary. When a provider omits
        // the end time, or two lines overlap, finish fading before replacing the row.
        if (boundary <= start) boundary = double.PositiveInfinity;
        var finish = end > start ? Math.Min(end.Value, boundary) : boundary;
        var duration = finish - start;
        var fadeIn = Math.Min(FadeInMs, (finish - displayStart) * .25);
        if (position < displayStart + fadeIn)
        {
            var remaining = 1 - (position - displayStart) / fadeIn;
            return 1 - remaining * remaining * remaining;
        }

        // Spend the fade in the rest after the last syllable whenever possible.
        // Keep a clear middle section even for very short, back-to-back lines.
        var fadeOut = FadeOutDuration(duration);
        var fadeEnd = Math.Min(finish + fadeOut, boundary);
        if (position >= fadeEnd) return 0;
        if (position <= fadeEnd - fadeOut) return 1;
        var t = (fadeEnd - position) / fadeOut;
        return t * t * (3 - 2 * t);
    }
}
