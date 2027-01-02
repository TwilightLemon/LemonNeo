using LemonNeo.Audio;

namespace LemonNeo.Application.Playback;

/// <summary>One clock per activated queue item, updated under the playback session lock.</summary>
internal sealed class PlaybackClock(TimeProvider clock)
{
    private long _sample;
    private TimeSpan _position;
    private TimeSpan? _output;
    private TimeSpan _played;
    private TimeSpan _elapsed;
    private TimeSpan _progress;
    private TimeSpan _covered;
    private bool _skipped;
    private bool _playing;
    private double _speed;
    private int _seeks;

    public PlaybackTimelineInfo Start(PlayerTimeline timeline, bool restored, double speed)
    {
        // Promotion happens after the first frames reach the device. Resume offsets are not audio.
        _skipped = restored && timeline.Position > TimeSpan.Zero;
        if (!restored)
        {
            _covered = timeline.Position;
            _played = timeline.OutputPosition ?? timeline.Position / speed;
        }
        Reset(timeline, true, speed, clock.GetTimestamp());
        return Snapshot(timeline);
    }

    private PlaybackTimelineInfo Snapshot(PlayerTimeline timeline) =>
        new(timeline.Position, timeline.Duration, _played, _skipped || _seeks != 0);

    private void Reset(PlayerTimeline timeline, bool playing, double speed, long now,
        TimeSpan elapsed = default, TimeSpan progress = default)
    {
        _elapsed = elapsed;
        _progress = progress;
        _sample = now;
        _position = timeline.Position;
        _output = timeline.OutputPosition;
        _speed = speed;
        _playing = playing;
    }

    // Polling clients can read the current interval without changing the next notification's baseline.
    public PlaybackTimelineInfo Peek(PlayerTimeline timeline) =>
        Measure(timeline, clock.GetTimestamp(), out _, out _);

    private PlaybackTimelineInfo Measure(PlayerTimeline timeline, long now, out TimeSpan elapsed, out TimeSpan progress)
    {
        elapsed = progress = TimeSpan.Zero;
        if (_seeks != 0) return Snapshot(timeline);
        if (timeline.HasEnded && timeline.Position == TimeSpan.Zero)
            timeline = timeline with { Position = timeline.Duration ?? _position };

        var played = _played;
        if (_playing && _output is { } previous && timeline.OutputPosition is { } output)
        {
            if (output > previous) played += output - previous;
        }
        else if (_playing && timeline.Position > _position)
        {
            // With only media position, bound a continuous run by both monotonic time and
            // actual progress. This absorbs poll jitter without counting stalled playback.
            elapsed = _elapsed + clock.GetElapsedTime(_sample, now);
            progress = _progress + (timeline.Position - _position) / _speed;
            played += Min(elapsed, progress) - Min(_elapsed, _progress);
        }
        return new(timeline.Position, timeline.Duration, played, _skipped);
    }

    public PlaybackTimelineInfo Sample(PlayerTimeline timeline, bool playing, double speed)
    {
        var now = clock.GetTimestamp();
        var sample = Measure(timeline, now, out var elapsed, out var progress);
        if (_seeks != 0) return sample;
        if (!_skipped && sample.Position > _covered) _covered = sample.Position;
        _played = sample.Played;
        if (!playing || speed != _speed) elapsed = progress = TimeSpan.Zero;
        Reset(timeline, playing, speed, now, elapsed, progress);
        return sample;
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;

    public void BeginSeek(PlayerTimeline timeline)
    {
        Sample(timeline, false, _speed);
        _seeks++;
    }

    public void EndSeek(PlayerTimeline timeline, bool playing)
    {
        if (_seeks == 0 || --_seeks != 0) return;
        _skipped = timeline.Position > _covered;
        Reset(timeline, playing, _speed, clock.GetTimestamp());
    }

    public void Switch(PlayerTimeline previous, PlayerTimeline next, bool playing, double speed)
    {
        Sample(previous, false, _speed);
        if (_seeks > 0) _skipped = previous.Position > _covered;
        _seeks = 0;
        Reset(next, playing, speed, clock.GetTimestamp());
    }
}
