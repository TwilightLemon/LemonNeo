using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

/// <summary>A single recording actually heard, excluding seeks, prefetch and pauses.</summary>
public sealed record ListeningRecord(ExternalMusicIdentity Recording, TimeSpan Played, TimeSpan? Duration,
    bool Completed);

public interface IListeningHistoryProvider : IMusicProvider, IAuthenticationProvider
{
    string PlaybackProviderId { get; }
    Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken);
}

/// <summary>Only implement for a dedicated personal radio action, never a general account blocklist.</summary>
public interface IRadioFeedbackProvider : IMusicProvider, IAuthenticationProvider
{
    Task DismissRecommendationAsync(string userId, MusicItemId song, CancellationToken cancellationToken);
}
