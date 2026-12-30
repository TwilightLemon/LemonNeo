using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.Kugou;

internal sealed record KugouSession(string UserId, string Token, string Mid, string? T1)
{
    public override string ToString() => nameof(KugouSession);

    public static (KugouSession, AccountSettings) ReadAuthorization(JsonElement data, string mid)
    {
        var profile = data.Field("userinfo", "user_info", "profile");
        var account = data.Field("account");
        var id = UserIdOf(data) ?? UserIdOf(account) ?? UserIdOf(profile);
        var token = data.Text("token") ?? account.Text("token") ?? profile.Text("token");
        if (id is null || !KugouTrackMapper.ValidId(id) || token is null ||
            UserIdOf(profile) is { } profileId && profileId != id ||
            UserIdOf(account) is { } accountId && accountId != id)
            throw new QrCodeLoginException(QrCodeLoginFailure.IncompleteAccount);

        var session = new KugouSession(id, token, mid, data.Text("t1") ?? account.Text("t1") ?? profile.Text("t1"));
        return (session, ReadProfile(data, id));
    }

    public static string? UserIdOf(JsonElement value) => value.Text("userid", "user_id", "userId", "uid");

    public static AccountSettings ReadProfile(JsonElement data, string id)
    {
        var profile = data.Field("userinfo", "user_info", "profile");
        var name = profile.Text("nickname", "nick_name", "username", "userName")
                   ?? data.Text("nickname", "nick_name", "username", "userName");
        var picture = profile.Text("pic", "avatar", "user_pic", "userPic", "avatarUrl")
                      ?? data.Text("pic", "avatar", "user_pic", "userPic", "avatarUrl");
        return new AccountSettings(id, name, KugouTrackMapper.Artwork(picture)?.AbsoluteUri);
    }
}

public sealed partial class KugouUserPlugin
{
    private const string SessionKey = "kugou-session";
    public AuthenticationState State { get; private set; } = new(false);

    private async Task<KugouSession?> ReadSessionAsync(CancellationToken cancellationToken)
    {
        var saved = await _credentials!.GetSecretAsync(SessionKey, cancellationToken);
        if (saved is null) return null;
        try
        {
            var session = JsonSerializer.Deserialize<KugouSession>(saved, KugouApiClient.JsonOptions);
            return session is { Token.Length: > 0 } && KugouTrackMapper.ValidId(session.UserId) &&
                   Guid.TryParseExact(session.Mid, "N", out _) ? session : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task RestoreSessionAsync(KugouSession saved, CancellationToken cancellationToken)
    {
        var account = _settings!.Get<AccountSettings>();
        _session = saved;
        State = account.UserId == saved.UserId
            ? new AuthenticationState(true, account.Nickname, saved.UserId, KugouTrackMapper.Artwork(account.AvatarUri))
            : new AuthenticationState(true, saved.UserId, saved.UserId);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var verified = await WithSessionAsync(GetProfileAsync, startup.Token);
            SetProfile(verified);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      error is ProviderException or OperationCanceledException)
        {
            // An offline startup keeps the last account. Only explicit rejection invalidates credentials.
        }
    }

    private async Task<AccountSettings> GetProfileAsync(KugouSession session, CancellationToken cancellationToken)
    {
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var response = await Api.RequestAsync("v3/get_my_info", cancellationToken, "usercenter.kugou.com",
            new() { ["plat"] = "1" }, new
            {
                visit_time = time,
                usertype = 1,
                p = KugouLoginProtocol.Encrypt(new { token = session.Token, clienttime = time }).ToUpperInvariant(),
                userid = long.Parse(session.UserId, CultureInfo.InvariantCulture)
            }, session);
        var data = response.Field("data");
        var profile = data.Field("userinfo", "user_info", "profile");
        if ((KugouSession.UserIdOf(profile) ?? KugouSession.UserIdOf(data)) != session.UserId)
            throw new ProviderException("Kugou did not confirm the expected account.");
        return KugouSession.ReadProfile(data, session.UserId);
    }

    private async Task CompleteLoginAsync(KugouSession session, AccountSettings? authorizedAccount,
        CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            // The QR endpoint has already confirmed the account. Browser cookies still need verification.
            var account = authorizedAccount;
            if (account is null)
            {
                account = await GetProfileAsync(session, cancellationToken);
                await GetPlaylistPageAsync(session, 1, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            await SaveSessionAsync(session, cancellationToken);
            SetProfile(account);
        }
        catch (KugouSessionExpiredException)
        {
            throw new ProviderException("Kugou rejected the sign-in. Please sign in again.");
        }
        catch (Exception error) when (authorizedAccount is not null &&
                                      error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new QrCodeLoginException(QrCodeLoginFailure.Storage);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private void SetProfile(AccountSettings account)
    {
        _settings!.Apply<AccountSettings>(_ => account);
        State = new AuthenticationState(true, account.Nickname ?? account.UserId, account.UserId,
            KugouTrackMapper.Artwork(account.AvatarUri));
    }

    private async Task SaveSessionAsync(KugouSession session, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(session, KugouApiClient.JsonOptions);
        await _credentials!.SetSecretAsync(SessionKey, json, cancellationToken);
        _session = session;
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        ReplaceAttempt(null);
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await ClearSessionAsync(cancellationToken);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task ClearSessionAsync(CancellationToken cancellationToken)
    {
        await _credentials!.DeleteSecretAsync(SessionKey, cancellationToken);
        _settings!.Apply<AccountSettings>(_ => new AccountSettings());
        _session = null;
        State = new AuthenticationState(false);
    }

    internal async Task<T> WithSessionAsync<T>(Func<KugouSession, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken, bool replayAfterRenewal = true)
    {
        const string signIn = "Please sign in to Kugou Music.";
        var session = _session ?? throw new ProviderException(signIn);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var result = await operation(session, token);
                token.ThrowIfCancellationRequested();
                if (_session?.UserId != session.UserId) throw new ProviderException("Kugou account changed.");
                return result;
            }
            catch (KugouSessionExpiredException)
            {
                session = await RenewRejectedSessionAsync(session, attempt == 0, token);
                if (!replayAfterRenewal) throw new ProviderException("Kugou rejected the request before renewal.");
            }
        }
    }

    private async Task<KugouSession> RenewRejectedSessionAsync(KugouSession rejected, bool canRenew,
        CancellationToken token)
    {
        const string signIn = "Please sign in to Kugou Music.";
        await _sessionGate.WaitAsync(token);
        try
        {
            if (_session?.UserId != rejected.UserId) throw new ProviderException(signIn);
            // Another request may have renewed the same account while this one was in flight.
            if (!ReferenceEquals(_session, rejected))
                return canRenew ? _session : throw new ProviderException(signIn);

            if (canRenew && rejected.T1 is not null)
            {
                try
                {
                    var refreshed = await KugouLoginProtocol.RenewAsync(Api, rejected, token);
                    await SaveSessionAsync(refreshed, token);
                    return refreshed;
                }
                catch (KugouSessionExpiredException)
                {
                    // Only a definite rejection removes the saved account. Transport errors propagate.
                }
            }
            await ClearSessionAsync(token);
            SessionExpired?.Invoke();
            throw new ProviderException(signIn);
        }
        finally
        {
            _sessionGate.Release();
        }
    }
}
