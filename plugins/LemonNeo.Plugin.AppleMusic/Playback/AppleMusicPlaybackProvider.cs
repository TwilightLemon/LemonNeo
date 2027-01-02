using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

internal sealed class AppleMusicPlaybackProvider(
    AppleMusicPlugin accounts,
    ILogger<AppleMusicPlaybackProvider> logger) : IMusicProvider, IPlaybackProvider
{
    internal const string ProviderId = MusicIdNamespaces.AppleMusic + "-playback";

    public string Id => ProviderId;
    public ProviderDescriptor Descriptor { get; } = new(
        "Apple Music Playback Source",
        "Resolves Apple Music catalog songs through the signed-in native helper.")
    {
        Icon = AppleMusicPlugin.BrandIcon
    };

    public MusicIdScheme PrimaryIdScheme { get; } = new(MusicIdNamespaces.AppleMusic, "catalog-song-id");

    public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
        CancellationToken cancellationToken = default)
    {
        if (accounts.Bridge is not { } bridge || !accounts.IsNativeSignedIn) return null;
        var songId = identity.Ids.FirstOrDefault(PrimaryIdScheme.Accepts)?.Value;
        if (songId is null) return null;

        try
        {
            var stream = await bridge.OpenStreamAsync(songId, QualityName(quality), cancellationToken);
            return new HttpPlaybackSource
            {
                Uri = stream.Uri,
                Quality = ReportedQuality(stream.Quality),
                IsDirectAudio = true
            };
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      error is NativeBridgeException or HttpRequestException or OperationCanceledException
                                          or TimeoutException)
        {
            logger.LogWarning(error, "Could not prepare the Apple Music playback stream.");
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
