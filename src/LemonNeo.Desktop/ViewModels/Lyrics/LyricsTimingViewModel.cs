using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Controls.Lyrics;

namespace LemonNeo.Desktop.ViewModels.Lyrics;

public sealed partial class LyricsTimingViewModel(Action refreshPosition) : ObservableObject
{
    private const int StepMilliseconds = 500;
    private MusicItemId? _trackId;
    public LyricTiming Mapping { get; private set; } = new();

    // Show forward movement as positive. The mapping stores the delay applied to lyric timestamps.
    public string OffsetLabel => $"{-Mapping.OffsetMilliseconds / 1000d:+0.0;−0.0;0.0} s";

    internal void SetTrack(MusicItemId? trackId)
    {
        if (_trackId == trackId) return;
        _trackId = trackId;
        SetMapping(new());
    }

    // A positive offset moves each lyric later. Allow negative lyric time before the first word.
    internal double ToLyricsMilliseconds(TimeSpan playbackTime) => Mapping.ToLyricsMilliseconds(playbackTime.TotalMilliseconds);

    internal double ToPlaybackSeconds(double lyricMilliseconds) => Mapping.ToPlaybackSeconds(lyricMilliseconds);

    [RelayCommand]
    private void Advance() => Adjust(-StepMilliseconds);

    [RelayCommand]
    private void Delay() => Adjust(StepMilliseconds);

    [RelayCommand]
    private void Reset() => Adjust(0);

    private void Adjust(int delta)
    {
        SetMapping(new(delta == 0 ? 0 : Mapping.OffsetMilliseconds + delta));
        refreshPosition();
    }

    private void SetMapping(LyricTiming timing)
    {
        if (Mapping == timing) return;
        Mapping = timing;
        OnPropertyChanged(nameof(Mapping));
        OnPropertyChanged(nameof(OffsetLabel));
    }
}
