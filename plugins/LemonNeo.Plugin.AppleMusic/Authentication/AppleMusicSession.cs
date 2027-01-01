using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Plugins;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    private const string SessionKey = "apple-music-web";
    private const string NativeSessionKey = "apple-music-native";

    internal NativeBridge? Bridge => _bridge;
    internal bool IsNativeSignedIn => _nativeSignedIn;

    private async Task InitializeNativeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        if (NativeBridge.FindExecutable() is not { } executable)
            return;
        _bridge = new NativeBridge(executable, Path.Combine(context.CacheDirectory, "native"),
            context.NetworkProxy, _logger!);
        try
        {
            var saved = await ReadSavedAsync(NativeSessionKey, cancellationToken);
            var status = await _bridge.GetSessionStatusAsync(cancellationToken);
            if (status is { SignedIn: true, HasStoreSession: true, UserToken.Length: > 0 })
            {
                var account = new SavedAccount(
                    status.UserToken!, status.Storefront ?? saved?.Storefront ?? "us",
                    status.AccountName ?? saved?.Name,
                    status.AccountId ?? saved?.ProfileId, saved?.Avatar);
                await _vault.SetSecretAsync(NativeSessionKey, JsonSerializer.Serialize(account),
                    cancellationToken);
                _session = CreateSession(account);
                _nativeSignedIn = true;
            }
            else if (!status.SignedIn && saved is not null)
            {
                await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                                      error is NativeBridgeException or OperationCanceledException or IOException or TimeoutException)
        {
            _logger?.LogWarning(error, "Could not start or inspect the Apple Music native helper.");
        }
    }

    private async Task<SavedAccount?> ReadSavedAsync(string key, CancellationToken cancellationToken)
    {
        if (await _vault.GetSecretAsync(key, cancellationToken) is not { } json) return null;
        try
        {
            if (JsonSerializer.Deserialize<SavedAccount>(json) is { Storefront.Length: 2 } account &&
                ValidToken(account.UserToken))
                return account;
        }
        catch (JsonException)
        {
            // A damaged session must not prevent a fresh login.
        }
        return null;
    }

    private async Task TrySignOutNativeAsync()
    {
        if (_bridge is not { } bridge) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await bridge.SignOutAsync(timeout.Token);
        }
        catch (Exception error) when (error is NativeBridgeException or OperationCanceledException or IOException
                                          or TimeoutException)
        {
            _logger?.LogWarning(error, "Could not clear the Apple Music native session.");
        }
    }

    public async Task<AuthenticationState?> CompleteWebLoginAsync(WebLoginRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Option != Login) return null;
        var cookie = request.Cookies.FirstOrDefault(c => c.Name == "media-user-token" && !c.Expired &&
            c.Domain.TrimStart('.').Equals(Login.StartUri.Host, StringComparison.OrdinalIgnoreCase) &&
            ValidToken(c.Value));
        if (cookie is null) return null;

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            var client = new AppleMusicClient(_player, cookie.Value);
            var storefront = await client.GetStorefrontAsync(cancellationToken);
            var profile = await client.GetProfileAsync(cancellationToken);
            var account = new SavedAccount(cookie.Value, storefront, profile?.Name, profile?.Id, profile?.Avatar);
            await _vault.SetSecretAsync(SessionKey, JsonSerializer.Serialize(account), cancellationToken);
            await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            await TrySignOutNativeAsync();
            _nativeSignedIn = false;
            _session = CreateSession(account);
            return State;
        }
        finally { _sessionGate.Release(); }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await TrySignOutNativeAsync();
            await _vault.DeleteSecretAsync(SessionKey, cancellationToken);
            await _vault.DeleteSecretAsync(NativeSessionKey, cancellationToken);
            _session = null;
            _nativeSignedIn = false;
        }
        finally { _sessionGate.Release(); }
    }

    private static bool ValidToken(string? token) => token is { Length: > 0 and <= 8192 } &&
        token.All(c => c is >= '!' and <= '~' and not ';' and not ',');

    private Session CreateSession(SavedAccount saved)
    {
        // Storefront identifies a territory, never a user. Without a social profile, isolate
        // mirrors by authorization rather than risking a sync with another account.
        var id = saved.ProfileId ?? "session-" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(saved.UserToken)).AsSpan(0, 12));
        var state = new AuthenticationState(true,
            saved.Name ?? $"Apple Music ({saved.Storefront.ToUpperInvariant()})", id, saved.Avatar);
        return new Session(state, new AppleMusicClient(_player, saved.UserToken, saved.Storefront));
    }

    private Session Current => _session ?? throw new ProviderException("Sign in to Apple Music first.");

    private sealed record Session(AuthenticationState State, AppleMusicClient Client);
}
