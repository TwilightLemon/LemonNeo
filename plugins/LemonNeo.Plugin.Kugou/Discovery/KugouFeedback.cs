using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin : IListeningHistoryProvider, IRadioFeedbackProvider
{
    public string PlaybackProviderId => KugouPlaybackProvider.ProviderId;

    public Task DismissRecommendationAsync(string userId, MusicItemId song, CancellationToken cancellationToken) =>
        WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId || song.ProviderId != ProviderId || string.IsNullOrWhiteSpace(song.RemoteId))
                throw new ProviderException("Invalid Kugou radio recommendation.");
            return ConfirmFeedback(await RequestRadioAsync(session, ct, song.RemoteId));
        }, cancellationToken, replayAfterRenewal: false);

    public Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken) =>
        WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId || !record.Recording.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase) ||
                !long.TryParse(record.Recording.GetValue("song-id"), out var mxid) || mxid <= 0 ||
                record.Played < TimeSpan.FromSeconds(1)) throw new ProviderException("Invalid Kugou listening record.");

            // The HTTPS history API accepts a play timestamp and count, not elapsed seconds.
            var ot = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var result = await Api.RequestAsync("playhistory/v1/upload_songs", ct, query: new() { ["plat"] = "3" },
                body: new
                {
                    songs = new[] { new { mxid, op = 1, ot, pc = 1 } }, token = session.Token,
                    userid = long.Parse(userId, CultureInfo.InvariantCulture)
                }, session: session);
            return ConfirmFeedback(result);
        }, cancellationToken, replayAfterRenewal: false);

    private static bool ConfirmFeedback(JsonElement result) =>
        result.Number("status") == 1 || result.Number("errcode", "error_code") == 0
            ? true : throw new ProviderException("Kugou did not confirm the update.");
}
