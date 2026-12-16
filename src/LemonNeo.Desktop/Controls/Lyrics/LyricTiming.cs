namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Maps the audio clock to absolute lyric timestamps, independently of line boundaries.</summary>
public sealed record LyricTiming(int OffsetMilliseconds = 0)
{
    public double ToLyricsMilliseconds(double playbackMs) => playbackMs - OffsetMilliseconds;

    public double ToPlaybackSeconds(double lyricMs) => (lyricMs + OffsetMilliseconds) / 1000;
}
