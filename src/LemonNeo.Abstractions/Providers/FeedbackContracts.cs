using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

/// <summary>Played is elapsed listening time. Completed indicates a natural end or gapless advance.</summary>
public sealed record ListeningRecord(ExternalMusicIdentity Recording, TimeSpan Played, TimeSpan? Duration,
    bool Completed);

/// <summary>Opt-in history for the account matching the recording namespace. Discovery is optional.</summary>
public interface IListeningHistoryProvider : IMusicProvider, IAuthenticationProvider
{
    /// <summary>The registered playback provider that supplies audio for this account.</summary>
    string PlaybackProviderId { get; }
    /// <summary>Verify the credential owner against userId. Honor cancellation and never replay the write.</summary>
    Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken);
}

/// <summary>Only implement for a dedicated personal radio action, never a general account blocklist.</summary>
public interface IRadioFeedbackProvider : IMusicProvider, IAuthenticationProvider
{
    Task DismissRecommendationAsync(string userId, MusicItemId song, CancellationToken cancellationToken);
}
