using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    public MusicIdScheme PrimaryIdScheme { get; } = new(MusicIdNamespaces.AppleMusic, "catalog-song-id");

    public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
        CancellationToken cancellationToken = default)
    {
        if (_bridge is null || !_nativeSignedIn) return null;
        var songId = identity.Ids.FirstOrDefault(PrimaryIdScheme.Accepts)?.Value;
        if (songId is null) return null;

        try
        {
            var stream = await _bridge.OpenStreamAsync(songId, QualityName(quality), cancellationToken);
            return new HttpPlaybackSource
            {
                Uri = stream.Uri,
                Quality = ReportedQuality(stream.Quality),
                IsDirectAudio = true,
                AllowCaching = false
            };
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      error is NativeBridgeException or HttpRequestException or OperationCanceledException
                                          or TimeoutException)
        {
            _logger?.LogWarning(error, "Could not prepare the Apple Music playback stream.");
            return null;
        }
    }

    private static string QualityName(AudioQuality quality) => quality switch
    {
        AudioQuality.Lossless => "lossless",
        AudioQuality.High or AudioQuality.Medium or AudioQuality.Low => "normal",
        _ => "hires"
    };

    private static AudioQuality? ReportedQuality(string quality) => quality switch
    {
        "hires" => AudioQuality.HiRes,
        "lossless" => AudioQuality.Lossless,
        "high" => AudioQuality.High,
        "medium" => AudioQuality.Medium,
        "low" => AudioQuality.Low,
        _ => null
    };
}
