using System.Net;
using LemonNeo.Abstractions.Providers;
using Microsoft.Extensions.Logging;
using static LemonNeo.Plugin.Netease.NeteaseApiClient;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<AuthMethod>>([AuthMethod.Browser]);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await Required(_credentials).DeleteSecretAsync(CookieKey, cancellationToken);
            Required(_settings).Apply<AccountSettings>(_ => new AccountSettings());
            _session = null;
            State = new AuthenticationState(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions() =>
        [new("Netease Music", new Uri(Site, "#/my/"))];

    public async Task<AuthenticationState?> CompleteWebLoginAsync(WebLoginRequest request,
        CancellationToken cancellationToken = default)
    {
        var cookies = new CookieContainer();
        foreach (var cookie in request.Cookies)
        {
            if (cookie.Name is not ("MUSIC_U" or "MUSIC_R_T" or "__csrf" or "os" or "appver")) continue;
            var domain = cookie.Domain.TrimStart('.');
            if (!Site.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) &&
                !Site.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                cookies.Add(cookie);
            }
            catch (CookieException)
            {
                // Browser cookies can contain characters rejected by .NET's cookie container.
            }
        }

        var accountUri = new Uri(Site, "api/nuser/account/get");
        if (cookies.GetCookies(accountUri)["MUSIC_U"] is not { Value.Length: > 0 }) return null;

        var cookieHeader = cookies.GetCookieHeader(accountUri);
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            var account = await Api.GetAccountAsync(cookieHeader, cancellationToken);
            await Required(_credentials).SetSecretAsync(CookieKey, cookieHeader, cancellationToken);
            Required(_settings).Apply<AccountSettings>(_ =>
                new AccountSettings(account.UserId, account.Nickname, account.AvatarUri?.AbsoluteUri));
            _session = new NeteaseSessionState(cookieHeader, DateTimeOffset.UtcNow.AddHours(12), Verified: true);
            State = new AuthenticationState(true, account.Nickname, account.UserId, account.AvatarUri);
            _logger?.LogInformation("Authenticated Netease user {UserId}.", account.UserId);
            return State;
        }
        finally
        {
            _sessionGate.Release();
        }
    }
}
