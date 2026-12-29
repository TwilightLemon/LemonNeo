using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

public sealed record ListeningSegment(string ProviderId, long StartedAt, ListeningRecord Record);

/// <summary>Runs under the session lock. Only the completed segment crosses the notification queue.</summary>
internal sealed class ListeningTracker
{
    private long _started;
    private long _sampled;
    private TimeSpan _heard;

    public ListeningSegment? Update(PlaybackSessionSnapshot previous, PlaybackSessionSnapshot current, long now)
    {
        var source = previous.SourceDetails;
        var next = current.SourceDetails;
        var changed = previous.RequestId != current.RequestId ||
                      previous.CurrentQueueItemId != current.CurrentQueueItemId ||
                      source?.ProviderId != next?.ProviderId || source?.SourceId != next?.SourceId ||
                      source?.IsCached != next?.IsCached ||
                      !Equals(source?.Identity, next?.Identity) ||
                      previous.State is not (PlaybackState.Playing or PlaybackState.Paused) ||
                      current.State is not (PlaybackState.Playing or PlaybackState.Paused);
        var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, now - _sampled));
        _sampled = now;
        if (previous.State == PlaybackState.Playing && source?.ProviderId is not null)
        {
            // A stalled stream contributes no time. A seek can never credit its skipped duration.
            var progress = current.Timeline.Position - previous.Timeline.Position;
            var advanced = progress.Ticks / Math.Max(.01, previous.PlaybackSpeed);
            if (!changed && advanced > 0 && advanced <= elapsed.Ticks + TimeSpan.TicksPerSecond / 2)
                _heard += TimeSpan.FromTicks((long)Math.Min(elapsed.Ticks, advanced));
        }
        if (!changed) return null;

        var heard = _heard;
        var started = _started;
        _heard = TimeSpan.Zero;
        _started = now;
        if (heard < TimeSpan.FromSeconds(1) || source is not { ProviderId: { } provider, IsCached: false } ||
            source.Source is FilePlaybackSource || source.SourceId.Namespace == MusicIdNamespaces.File) return null;

        var identity = source.Identity ?? new ExternalMusicIdentity([source.SourceId]);
        if (!identity.Ids.Contains(source.SourceId)) return null;
        var duration = previous.Timeline.Duration;
        var completed = duration is { } length && previous.Timeline.Position >= length - TimeSpan.FromMilliseconds(500);
        return new ListeningSegment(provider, started, new ListeningRecord(identity, heard, duration, completed));
    }
}
