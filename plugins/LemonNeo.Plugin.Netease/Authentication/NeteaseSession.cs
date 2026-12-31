using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Microsoft.Extensions.Logging;
using static LemonNeo.Plugin.Netease.NeteaseApiClient;
using static LemonNeo.Plugin.Netease.NeteaseJson;
using static LemonNeo.Plugin.Netease.NeteaseTrackMapper;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    private const string CookieKey = "music-163-cookie";
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private NeteaseSessionState? _session;

    public AuthenticationState State { get; private set; } = new(false);

    private async Task RestoreSessionAsync(string? cookie, AccountSettings account,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cookie)) return;
        _session = new NeteaseSessionState(cookie, default);
        if (!string.IsNullOrWhiteSpace(account.UserId))
            State = new AuthenticationState(true, account.Nickname ?? account.UserId, account.UserId,
                TryCreateAvatarUri(account.AvatarUri));
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(TimeSpan.FromSeconds(4));
        try { await GetCookieAsync(startup.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The next request will retry the refresh.
        }
    }

    private async Task<string?> GetCookieAsync(CancellationToken cancellationToken, string? rejected = null)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_session is not { } session) return null;
            var cookie = session.Cookie;
            if (rejected is null && DateTimeOffset.UtcNow < session.NextRefresh) return cookie;
            if (rejected is not null && rejected != cookie) return cookie;

            try
            {
                var cookies = new CookieContainer();
                foreach (var pair in cookie.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    try { cookies.SetCookies(Site, pair); }
                    catch (CookieException) { }
                }

                using var response = await Api.RequestJsonAsync("api/login/token/refresh", cookie, cancellationToken,
                    cookies, HttpMethod.Post);
                var code = ReadInt32(response.RootElement, "code");
                if (IsExpiredSession(code))
                {
                    // Some older cookies cannot be renewed but can still authenticate.
                    using var profile = await Api.RequestJsonAsync("api/nuser/account/get", cookie, cancellationToken);
                    if (!profile.RootElement.TryGetProperty("profile", out var value) ||
                        value.ValueKind != JsonValueKind.Object || !TryReadId(value, "userId", out _))
                    {
                        var profileCode = ReadInt32(profile.RootElement, "code");
                        if (IsExpiredSession(profileCode) || profileCode == 200)
                        {
                            _session = null;
                            State = new AuthenticationState(false);
                            SessionExpired?.Invoke();
                            return null;
                        }
                        EnsureApiSuccess(profile.RootElement);
                    }
                    _session = session with { NextRefresh = DateTimeOffset.UtcNow.AddHours(1) };
                    return cookie;
                }
                if (code != 200) throw new ProviderException($"Netease session refresh returned code {code}.");
                var refreshed = cookies.GetCookieHeader(Site);
                if (cookies.GetCookies(Site)["MUSIC_U"] is not { Value.Length: > 0 })
                    throw new ProviderException("Netease did not return an authenticated session.");

                AccountSettings? account = null;
                if (!State.IsAuthenticated)
                {
                    var profile = await Api.GetAccountAsync(refreshed, cancellationToken);
                    account = new AccountSettings(profile.UserId, profile.Nickname, profile.AvatarUri?.AbsoluteUri);
                }
                if (refreshed != cookie)
                    await Required(_credentials).SetSecretAsync(CookieKey, refreshed, CancellationToken.None);
                if (account is not null)
                {
                    Required(_settings).Apply<AccountSettings>(_ => account);
                    State = new AuthenticationState(true, account.Nickname, account.UserId, TryCreateAvatarUri(account.AvatarUri));
                }
                _session = new NeteaseSessionState(refreshed, DateTimeOffset.UtcNow.AddHours(12),
                    account is not null || (refreshed == cookie && session.Verified));
                return refreshed;
            }
            catch (Exception exception) when (exception is HttpRequestException or ProviderException or CookieException ||
                                              exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _session = session with { NextRefresh = DateTimeOffset.UtcNow.AddMinutes(5) };
                _logger?.LogWarning("Netease session refresh failed. The saved session will be retried.");
                return cookie;
            }
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task<(string Cookie, string UserId)> RequiredAuthenticationAsync(CancellationToken cancellationToken)
    {
        var cookie = await GetCookieAsync(cancellationToken);
        if (cookie is null || State is not { IsAuthenticated: true, UserId: { } id })
            throw new ProviderException("Sign in to Netease Music to access your library.");
        return (cookie, id);
    }

    internal async Task<JsonDocument> GetAuthenticatedJsonAsync(string path, CancellationToken cancellationToken)
    {
        var (cookie, _) = await RequiredAuthenticationAsync(cancellationToken);
        var document = await Api.RequestJsonAsync(path, cookie, cancellationToken);
        if (!IsExpiredSession(ReadInt32(document.RootElement, "code"))) return document;
        document.Dispose();
        if (await GetCookieAsync(cancellationToken, cookie) is not { } refreshed || refreshed == cookie)
            throw new ProviderException("Sign in again to access your Netease Music library.");
        return await Api.RequestJsonAsync(path, refreshed, cancellationToken);
    }

    private static bool IsExpiredSession(int? code) => code is 301 or 401;

    private async Task<JsonElement> PostFormAsync(string userId, string path, Dictionary<string, string> form,
        CancellationToken ct, string failure)
    {
        var account = State;
        var (cookie, current) = await RequiredAuthenticationAsync(ct);
        if (userId != current || !ReferenceEquals(account, State) ||
            _session is not { } session || session.Cookie != cookie)
            throw new ProviderException("Netease account changed.");
        // The vault and account settings are saved independently. Recheck restored or renewed cookies once.
        if (!session.Verified)
        {
            var profile = await Api.GetAccountAsync(cookie, ct);
            if (profile.UserId != userId || !ReferenceEquals(account, State) || _session?.Cookie != cookie)
                throw new ProviderException("Netease account changed.");
            // A concurrent renewal must not be overwritten with the cookie we just checked.
            Interlocked.CompareExchange(ref _session, session with { Verified = true }, session);
        }
        var csrf = cookie.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("__csrf=", StringComparison.Ordinal))?[7..];
        if (csrf is not null) form["csrf_token"] = csrf;
        using var document = await Api.RequestJsonAsync(path, cookie, ct, method: HttpMethod.Post, form: form);
        var code = ReadInt32(document.RootElement, "code");
        if (IsExpiredSession(code)) await GetCookieAsync(ct, cookie);
        if (code != 200) throw new ProviderException(failure);
        return document.RootElement.Clone();
    }
}
