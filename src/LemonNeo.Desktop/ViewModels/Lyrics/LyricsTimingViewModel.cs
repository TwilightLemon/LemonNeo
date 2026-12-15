using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Music;

namespace LemonNeo.Desktop.ViewModels.Lyrics;

public sealed partial class LyricsTimingViewModel(Action refreshPosition) : ObservableObject
{
    private const int StepMilliseconds = 500;
    private MusicItemId? _trackId;
    private int _offsetMilliseconds;

    public string OffsetLabel => $"{_offsetMilliseconds / 1000d:+0.0;−0.0;0.0} s";

    internal void SetTrack(MusicItemId? trackId)
    {
        if (_trackId == trackId) return;
        _trackId = trackId;
        SetProperty(ref _offsetMilliseconds, 0, nameof(OffsetLabel));
    }

    // A positive offset moves each lyric later. Allow negative lyric time before the first word.
    internal double ToLyricsMilliseconds(TimeSpan playbackTime) => playbackTime.TotalMilliseconds - _offsetMilliseconds;

    internal double ToPlaybackSeconds(double lyricMilliseconds) => (lyricMilliseconds + _offsetMilliseconds) / 1000;

    [RelayCommand]
    private void Advance() => SetOffset(_offsetMilliseconds - StepMilliseconds);

    [RelayCommand]
    private void Delay() => SetOffset(_offsetMilliseconds + StepMilliseconds);

    [RelayCommand]
    private void Reset() => SetOffset(0);

    private void SetOffset(int milliseconds)
    {
        if (SetProperty(ref _offsetMilliseconds, milliseconds, nameof(OffsetLabel))) refreshPosition();
    }
}
