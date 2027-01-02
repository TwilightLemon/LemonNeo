using LemonNeo.Audio;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Playback;

internal enum ListeningEnd { Interrupt, Poll, Gapless }

/// <summary>One elapsed playback clock per queue item. All transitions run under the session lock.</summary>
internal sealed class ListeningSession(TimeProvider clock, Action<MusicItemId> recordPlay)
{
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(30);
    private MusicItemId? _track;
    private TimeSpan _played;
    private TimeSpan _segmentElapsed;
    private TimeSpan _segmentProgress;
    private double _speed;
    private TimeSpan _position;
    private TimeSpan _covered;
    private bool _skipped;
    private long _sample;
    private bool _playing;
    private TimeSpan? _duration;
    private bool _counted;
    private int _seeks;

    internal ListeningHistory History { get; } = new();
    internal bool IsTracking => _track is not null;

    internal void Start(MusicItemId track, PlaybackSourceDetails source, TimeSpan position,
        TimeSpan? duration = null, bool restored = false, double speed = 1)
    {
        _track = track;
        _counted = false;
        History.Start(source);
        _played = TimeSpan.Zero;
        _speed = speed;
        _duration = duration > TimeSpan.Zero ? duration : null;
        _covered = restored ? TimeSpan.Zero : position;
        _skipped = position > _covered;
        _seeks = 0;
        Reset(position, true);
    }

    private void Reset(TimeSpan position, bool playing, bool continuous = false)
    {
        if (!continuous) _segmentElapsed = _segmentProgress = TimeSpan.Zero;
        _sample = clock.GetTimestamp();
        _position = position;
        _playing = playing;
    }

    internal void Sample(TimeSpan position, bool playing, double? speed = null, TimeSpan? duration = null)
    {
        if (_track is null || _seeks != 0) return;
        if (duration > TimeSpan.Zero) _duration = duration;
        // Only an explicit seek back into the heard portion can repair a gap. The
        // decoder itself can round the position on resume or reset it at the end.
        if (!_skipped && position > _covered) _covered = position;
        var advanced = _playing && position > _position;
        if (advanced)
        {
            // Bound a continuous run by both clocks. Summing before taking the minimum
            // absorbs decoder jitter without crediting a whole tick for partial buffering.
            var before = MinDuration(_segmentElapsed, _segmentProgress);
            _segmentElapsed += clock.GetElapsedTime(_sample);
            _segmentProgress += (position - _position) / _speed;
            _played += MinDuration(_segmentElapsed, _segmentProgress) - before;
        }
        // At slow speed we can reach 30 seconds of listening before the decoder
        // knows whether the recording itself is shorter than the threshold.
        if (_played >= Threshold && (_duration ?? position) >= Threshold) CountOnce();
        Reset(position, playing, advanced && playing && (speed is null || speed == _speed));
        _speed = speed ?? _speed;
    }

    private static TimeSpan MinDuration(TimeSpan elapsed, TimeSpan progress) =>
        elapsed < progress ? elapsed : progress;

    internal void BeginSeek(TimeSpan position)
    {
        if (!IsTracking) return;
        Sample(position, false);
        _seeks++;
    }

    internal void EndSeek(TimeSpan position, bool playing)
    {
        if (_seeks == 0 || --_seeks != 0) return;
        _skipped = position > _covered;
        Reset(position, playing);
    }

    internal void Switch(PlaybackSourceDetails previous, PlaybackSourceDetails next, TimeSpan? duration,
        TimeSpan position, TimeSpan start, bool playing)
    {
        if (!IsTracking) return;
        Sample(position, false, duration: duration);
        History.Switch(previous, next, _duration, _played);
        // Decoder precision can differ. A pending seek on the detached stream cannot resume this one.
        if (_seeks > 0) _skipped = position > _covered;
        if (!_skipped && start > _covered) _covered = start;
        _seeks = 0;
        Reset(start, playing);
    }

    // A replacement or stop can reach an ended stream before the next monitor poll.
    // Only a successful gapless handoff can prove completion without the previous cursor.
    internal bool TryEnd(ListeningEnd reason, TimeSpan? duration, PlayerTimeline? timeline = null)
    {
        if (_track is null) return false;
        var completed = reason == ListeningEnd.Gapless || timeline is { HasEnded: true };
        if (reason == ListeningEnd.Poll && !completed) return false;

        if (timeline?.Duration > TimeSpan.Zero) duration = timeline.Duration;
        if (duration > TimeSpan.Zero) _duration = duration;
        var position = timeline?.Position;
        if (completed && (position is null || position == TimeSpan.Zero)) position = _duration;
        if (position is { } last) Sample(last, false);
        if (completed && _seeks == 0 && _duration < Threshold && !_skipped && _played > TimeSpan.Zero)
            CountOnce();
        History.End(_played, _duration, completed);
        _track = null;
        return completed;
    }

    private void CountOnce()
    {
        if (_counted || _track is not { } id) return;
        _counted = true;
        recordPlay(id);
    }
}
