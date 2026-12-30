using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin : IListeningHistoryProvider, IRadioFeedbackProvider
{
    private static readonly JsonSerializerOptions FeedbackJson = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    public string PlaybackProviderId => ProviderId;

    public Task DismissRecommendationAsync(string userId, MusicItemId song, CancellationToken cancellationToken) =>
        FeedbackAsync(userId, "api/radio/trash/add", new()
        {
            ["songId"] = SongId(song), ["alg"] = "RT"
        }, cancellationToken);

    public Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken)
    {
        var logs = ListeningLog(record);
        return FeedbackAsync(userId, "api/feedback/weblog", new() { ["logs"] = logs }, cancellationToken);
    }

    internal static string ListeningLog(ListeningRecord record)
    {
        var id = SongId(new MusicItemId(record.Recording.Namespace, record.Recording.GetValue("song-id") ?? ""));
        if (record.Played < TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(record));
        return JsonSerializer.Serialize(new[]
        {
            new
            {
                action = "play",
                json = new
                {
                    id, type = "song", time = (long)record.Played.TotalSeconds,
                    end = record.Completed ? "playend" : "interrupt", download = 0, mainsite = 1
                }
            }
        }, FeedbackJson);
    }

    private static string SongId(MusicItemId id) =>
        string.Equals(id.ProviderId, ProviderId, StringComparison.OrdinalIgnoreCase) &&
        long.TryParse(id.RemoteId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? id.RemoteId : throw new ProviderException("Invalid Netease song ID.");

    private async Task<JsonElement> FeedbackAsync(string userId, string path, Dictionary<string, string> form,
        CancellationToken ct) =>
        await PostFormAsync(userId, path, form, ct, "Netease rejected feedback.");

    internal async Task<JsonElement> PostFormAsync(string userId, string path, Dictionary<string, string> form,
        CancellationToken ct, string failure)
    {
        var account = State;
        var (cookie, current) = await RequiredAuthenticationAsync(ct);
        if (userId != current || !ReferenceEquals(account, State))
            throw new ProviderException("Netease account changed.");
        // The vault and account settings are saved independently. Recheck restored or renewed cookies once.
        if (_verifiedCookie != cookie)
        {
            var profile = await GetAccountAsync(cookie, ct);
            if (profile.UserId != userId || !ReferenceEquals(account, State) || cookie != _cookie)
                throw new ProviderException("Netease account changed.");
            _verifiedCookie = cookie;
        }
        var csrf = cookie.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("__csrf=", StringComparison.Ordinal))?[7..];
        if (csrf is not null) form["csrf_token"] = csrf;
        using var document = await RequestJsonAsync(path, cookie, ct, method: HttpMethod.Post, form: form);
        var code = ReadInt32(document.RootElement, "code");
        if (IsExpiredSession(code)) await GetCookieAsync(ct, cookie);
        if (code != 200) throw new ProviderException(failure);
        return document.RootElement.Clone();
    }
}
