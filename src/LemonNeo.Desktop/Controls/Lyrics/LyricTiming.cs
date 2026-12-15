namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Maps the audio clock to absolute lyric timestamps, independently of line boundaries.</summary>
public sealed record LyricTiming(int OffsetMilliseconds = 0, double RatePercent = 100, double AnchorMilliseconds = 0)
{
    private double Rate => RatePercent / 100;

    public double ToLyricsMilliseconds(double playbackMs) =>
        (playbackMs - OffsetMilliseconds) * Rate + AnchorMilliseconds;

    public double ToPlaybackSeconds(double lyricMs) =>
        ((lyricMs - AnchorMilliseconds) / Rate + OffsetMilliseconds) / 1000;

    // Changing the rate must leave the word currently being sung exactly where it is.
    public LyricTiming WithRate(double percent, double playbackMs) => this with
    {
        RatePercent = percent,
        AnchorMilliseconds = ToLyricsMilliseconds(playbackMs) - (playbackMs - OffsetMilliseconds) * (percent / 100)
    };
}
